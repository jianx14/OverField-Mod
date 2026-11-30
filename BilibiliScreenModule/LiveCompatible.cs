using System.Diagnostics;
using System.Globalization;

namespace BilibiliScreenModule;

// Finite sealed MP4 fallback. One guarded FLV connection feeds a persistent FFmpeg segment muxer.
public sealed partial class LiveSource
{
    private const int CompatibleMaxSegments = 8;
    private const int CompatibleKeepServed = 2;
    private const long CompatibleMaxSegmentBytes = 64L * 1024 * 1024;
    private const long CompatibleMaxTotalBytes = 128L * 1024 * 1024;
    private const int CompatibleSeconds = 4;
    private readonly object compatibleGate = new();
    private readonly Queue<CompatibleSegment> compatibleReady = new();
    private readonly Queue<string> compatibleServed = new();
    private CancellationTokenSource? compatibleSession;
    private Task? compatibleProducer;
    private Process? compatibleProcess;
    private string? compatibleDirectory;
    private TaskCompletionSource<CompatibleSegment>? compatibleFirstReady;
    private sealed record CompatibleSegment(string Path, string Url);

    public async Task<string> ResolveCompatibleAsync(long roomId, CancellationToken token)
    {
        await ResolveAsync(roomId, token).ConfigureAwait(false);
        StopCompatible();
        if (compatibleProducer != null) { try { await compatibleProducer.ConfigureAwait(false); } catch { } }
        token.ThrowIfCancellationRequested();
        string key; CancellationTokenSource active;
        lock (gate)
        {
            key = capability;
            active = CancellationTokenSource.CreateLinkedTokenSource(session?.Token ?? lifetime.Token, token);
            compatibleSession = active;
            compatibleFirstReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            compatibleReady.Clear(); compatibleServed.Clear();
            compatibleDirectory = Path.Combine(BilibiliPaths.DataDirectory ?? throw new IOException("直播缓存目录不可用"), "live-cache", key);
            Directory.CreateDirectory(compatibleDirectory);
            status = "Buffering";
        }
        compatibleProducer = Task.Run(() => ProduceCompatibleAsync(key, active));
        try
        {
            var deadline = DateTime.UtcNow.AddSeconds(30);
            var first = await compatibleFirstReady.Task.WaitAsync(TimeSpan.FromSeconds(30), token).ConfigureAwait(false);
            // Keep one sealed segment ahead so the standby decoder can prepare while the first plays.
            while (CompletedSegmentCount == 0)
            {
                active.Token.ThrowIfCancellationRequested();
                if (Error != null) throw new IOException("直播预缓冲失败");
                if (DateTime.UtcNow >= deadline) throw new TimeoutException("直播预缓冲超时");
                await Task.Delay(50, active.Token).ConfigureAwait(false);
            }
            lock (gate) status = "Playing";
            return first.Url;
        }
        catch { StopCompatible(); throw; }
    }

    public bool TryTakeNext(out string url)
    {
        lock (compatibleGate)
        {
            if (compatibleReady.Count == 0) { url = ""; return false; }
            var segment = compatibleReady.Dequeue();
            compatibleServed.Enqueue(segment.Path);
            while (compatibleServed.Count > CompatibleKeepServed) TryDelete(compatibleServed.Dequeue());
            url = segment.Url; return true;
        }
    }
    public int CompletedSegmentCount { get { lock (compatibleGate) return compatibleReady.Count; } }

    private async Task ProduceCompatibleAsync(string key, CancellationTokenSource active)
    {
        string? directory; lock (compatibleGate) directory = compatibleDirectory;
        if (directory == null) return;
        string list = Path.Combine(directory, "segments.csv");
        string pattern = Path.Combine(directory, "segment-%05d.mp4");
        string input = "http://" + authority + "/" + key + "/source.flv";
        using var process = new Process();
        process.StartInfo = new ProcessStartInfo { FileName = BilibiliMediaTools.FfmpegPath, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (string a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "http,tcp", "-i", input,
            "-map", "0:v:0", "-map", "0:a:0?", "-c", "copy", "-f", "segment", "-segment_time", CompatibleSeconds.ToString(CultureInfo.InvariantCulture),
            "-reset_timestamps", "1", "-segment_format", "mp4", "-segment_format_options", "movflags=+faststart", "-segment_list", list,
            "-segment_list_type", "csv", "-segment_list_size", "12", "-segment_list_flags", "+live", pattern }) process.StartInfo.ArgumentList.Add(a);
        lock (compatibleGate) compatibleProcess = process;
        Task stderr = Task.CompletedTask, stdout = Task.CompletedTask;
        try
        {
            active.Token.ThrowIfCancellationRequested();
            process.Start(); Volatile.Write(ref activeProcessId, process.Id);
            if (active.IsCancellationRequested) { Kill(process); active.Token.ThrowIfCancellationRequested(); }
            stderr = DiscardAsync(process.StandardError.BaseStream, active.Token);
            stdout = DiscardAsync(process.StandardOutput.BaseStream, active.Token);
            var published = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            while (!active.IsCancellationRequested)
            {
                PublishClosedSegments(key, directory, list, published);
                if (Directory.EnumerateFiles(directory, "*.mp4").Any(p => new FileInfo(p).Length > CompatibleMaxSegmentBytes)) throw new IOException("Live segment limit reached.");
                if (DirectorySize(directory) > CompatibleMaxTotalBytes) TrimCompatible(directory, published);
                if (DirectorySize(directory) > CompatibleMaxTotalBytes) throw new IOException("Live cache limit reached.");
                if (process.HasExited) break;
                await Task.Delay(250, active.Token).ConfigureAwait(false);
            }
            PublishClosedSegments(key, directory, list, published);
            if (!active.IsCancellationRequested)
            {
                if (process.ExitCode != 0) throw new IOException("Live remux failed.");
                lock (gate) { if (capability == key) { status = "Stopped"; error = "直播源已结束，请重连"; } }
                await Task.Delay(Timeout.Infinite, active.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (active.IsCancellationRequested) { }
        catch { lock (gate) { if (capability == key) { status = "Error"; error = "兼容直播片段生成失败"; } } compatibleFirstReady?.TrySetException(new IOException("兼容直播片段生成失败")); }
        finally
        {
            Kill(process);
            try { await process.WaitForExitAsync().ConfigureAwait(false); } catch { }
            try { await Task.WhenAll(stderr, stdout).ConfigureAwait(false); } catch { }
            Volatile.Write(ref activeProcessId, 0);
            lock (compatibleGate) compatibleProcess = null;
            active.Dispose();
            await DeleteAllCompatibleAsync().ConfigureAwait(false);
        }
    }

    private void PublishClosedSegments(string key, string directory, string list, HashSet<string> published)
    {
        if (!File.Exists(list)) return;
        string[] lines;
        try { using var file = new FileStream(list, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); using var reader = new StreamReader(file); lines = reader.ReadToEnd().Split('\n'); } catch (IOException) { return; }
        var stillListed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines)
        {
            string name = line.Split(',')[0].Trim().Trim('"');
            if (name.Length == 0 || !name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)) continue;
            string path = Path.IsPathRooted(name) ? name : Path.Combine(directory, name);
            stillListed.Add(path);
            if (published.Contains(path) || !File.Exists(path)) continue;
            var info = new FileInfo(path);
            if (info.Length <= 1024 || info.Length > CompatibleMaxSegmentBytes) { if (info.Length > CompatibleMaxSegmentBytes) TryDelete(path); continue; }
            published.Add(path);
            var item = new CompatibleSegment(path, "http://" + authority + "/" + key + "/segment/" + Path.GetFileName(path));
            lock (compatibleGate)
            {
                if (compatibleFirstReady?.Task.IsCompleted == false)
                {
                    compatibleServed.Enqueue(item.Path);
                    compatibleFirstReady.TrySetResult(item);
                }
                else
                {
                    while (compatibleReady.Count >= CompatibleMaxSegments) TryDelete(compatibleReady.Dequeue().Path);
                    compatibleReady.Enqueue(item);
                }
            }
        }
        published.RemoveWhere(path => !stillListed.Contains(path));
        if (stillListed.Count > 0)
        {
            string newest = stillListed.OrderBy(p => p, StringComparer.Ordinal).Last();
            lock (compatibleGate)
            {
                var keep = new HashSet<string>(compatibleReady.Select(p => p.Path).Concat(compatibleServed), StringComparer.OrdinalIgnoreCase);
                foreach (var file in Directory.EnumerateFiles(directory, "*.mp4"))
                    if (!keep.Contains(file) && StringComparer.Ordinal.Compare(file, newest) < 0) TryDelete(file);
            }
        }
    }

    private void TrimCompatible(string directory, HashSet<string> published)
    {
        lock (compatibleGate)
        {
            while (DirectorySize(directory) > CompatibleMaxTotalBytes && compatibleReady.Count > 1)
            {
                var item = compatibleReady.Dequeue(); published.Add(item.Path); TryDelete(item.Path);
            }
        }
    }
    private static long DirectorySize(string directory) { try { return Directory.EnumerateFiles(directory, "*.mp4").Sum(p => new FileInfo(p).Length); } catch { return 0; } }
    private void StopCompatible()
    {
        CancellationTokenSource? c; Process? p;
        lock (compatibleGate) { c = compatibleSession; compatibleSession = null; p = compatibleProcess; compatibleFirstReady?.TrySetCanceled(); compatibleFirstReady = null; }
        try { c?.Cancel(); } catch { }
        if (p != null) Kill(p);
    }
    private async Task DeleteAllCompatibleAsync()
    {
        string? d; lock (compatibleGate) { d = compatibleDirectory; compatibleDirectory = null; compatibleReady.Clear(); compatibleServed.Clear(); }
        if (d == null) return;
        for (int i = 0; i < 8; i++)
        {
            try { if (Directory.Exists(d)) Directory.Delete(d, true); return; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            await Task.Delay(250).ConfigureAwait(false);
        }
    }
    private static void TryDelete(string path) { try { File.Delete(path); } catch { } }
}
