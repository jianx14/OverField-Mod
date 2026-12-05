using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace BilibiliScreenModule
{
    public sealed partial class BilibiliSource
    {
        private ProgressiveState? progressive;
        public bool IsStreaming => Volatile.Read(ref progressive) is ProgressiveState state && !state.Local;
        public bool IsCacheComplete => Volatile.Read(ref progressive) is ProgressiveState state && (state.Local || state.Producer.IsCompletedSuccessfully);
        public string? StreamError => Volatile.Read(ref progressive)?.Error;
        public bool CanCompleteCache => IsStreaming || PlaybackMode == "ProgressiveProxy";

        // Only sealed files are handed to Unity directly. Growing fragments still use the proxy.
        public string GetPlaybackUrl(string resolvedUrl)
        {
            string? path = Volatile.Read(ref localMedia);
            var state = Volatile.Read(ref progressive);
            if (path == null && state?.Local == true) path = state.LocalPath;
            // Unity's Windows backend can strip file:// without decoding %20, then
            // report a nonempty file as empty. VideoPlayer accepts absolute file paths.
            // Keep spaces, Unicode and literal percent signs exactly as stored on disk.
            return path == null ? resolvedUrl : Path.GetFullPath(path);
        }

        private async Task<string> CacheProxyAsync(CancellationToken token)
        {
            var uri = Volatile.Read(ref upstream);
            if (uri == null) return localUrl;
            string root = BilibiliPaths.DataDirectory ?? throw new InvalidOperationException("本机媒体目录不可用");
            string directory = Path.Combine(root, "cache", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            bool success = false;
            try
            {
                string output = Path.Combine(directory, "movie.mp4");
                var candidates = Volatile.Read(ref upstreamCandidates);
                if (candidates.Length == 0) candidates = new[] { uri };
                long remaining = DashMedia.MaxBytes;
                bool downloaded = false;
                string failure = "无可用CDN";
                int attempted = 0;
                foreach (var candidate in candidates)
                {
                    token.ThrowIfCancellationRequested();
                    if (remaining <= 0) break;
                    attempted++;
                    try
                    {
                        await DownloadAsync(candidate, output, remaining, "完整 MP4", token, count => remaining -= count).ConfigureAwait(false);
                        using (var probe = File.OpenRead(output))
                        {
                            var header = new byte[12];
                            if (probe.Read(header, 0, header.Length) != header.Length || header[4] != 'f' || header[5] != 't' || header[6] != 'y' || header[7] != 'p')
                                throw new MediaFailure("CDN返回内容不是MP4文件");
                        }
                        downloaded = true;
                        break;
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex) when (ex is InvalidOperationException || ex is HttpRequestException || ex is IOException || ex is OperationCanceledException)
                    {
                        failure = ex is OperationCanceledException ? "当前CDN响应超时" : FailureSummary(ex);
                        File.Delete(output); // A failed attempt must not poison the next CreateNew download.
                        Status = "正在尝试备用CDN（" + attempted + "/" + candidates.Length + "）：" + failure;
                    }
                }
                if (!downloaded) throw new MediaFailure("已尝试" + attempted + "个CDN；" + failure);
                token.ThrowIfCancellationRequested();
                mediaDirectories.Add(directory);
                Volatile.Write(ref localMedia, output);
                Volatile.Write(ref upstream, null);
                RetireCache(directory);
                PlaybackMode = "Mp4Local";
                Status = "就绪：MP4 已完整缓存，改用本地文件播放";
                success = true;
                return localUrl;
            }
            finally { if (!success) DashMedia.DeleteDirectory(directory); }
        }

        private sealed class ProgressiveState
        {
            internal readonly CancellationTokenSource Cancellation;
            internal readonly string Directory, Output, Prefix;
            internal readonly DashMedia Tracks;
            internal Task Producer = Task.CompletedTask;
            internal long Downloaded;
            internal volatile bool Local;
            internal string? Error;
            internal string? LocalPath;
            internal CancellationToken Caller;
            internal bool FallbackAttempted;
            internal CancellationTokenRegistration Cleanup, FallbackCleanup;
            internal ProgressiveState(DashMedia tracks, string directory, string prefix, CancellationTokenSource cancellation)
            { Tracks = tracks; Directory = directory; Output = Path.Combine(directory, "stream.mp4"); Prefix = prefix; Cancellation = cancellation; }
        }

        private async Task<string> StartProgressiveAsync(DashMedia tracks, CancellationToken caller, CancellationToken startup)
        {
            string root = BilibiliPaths.DataDirectory ?? throw new InvalidOperationException("本机媒体目录不可用");
            string id = Guid.NewGuid().ToString("N");
            string directory = Path.Combine(root, "cache", id);
            Directory.CreateDirectory(directory);
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(caller, lifetime.Token);
            cancellation.CancelAfter(TimeSpan.FromHours(4));
            var state = new ProgressiveState(tracks, directory, route.Substring(0, route.LastIndexOf('/') + 1) + id + "/", cancellation);
            state.Caller = caller;
            state.Cleanup = cancellation.Token.Register(() => { state.Error ??= "DASH 缓存已取消"; DashMedia.DeleteDirectory(directory); });
            Volatile.Write(ref progressive, state);
            Volatile.Write(ref upstream, null);
            Volatile.Write(ref localMedia, null);
            RetireCache(null);
            state.Producer = ProduceAsync(state);
            try
            {
                while (!HasPlayableFragment(state.Output))
                {
                    startup.ThrowIfCancellationRequested();
                    state.Cancellation.Token.ThrowIfCancellationRequested();
                    if (state.Producer.IsCompleted) { await state.Producer.ConfigureAwait(false); throw new InvalidOperationException("No playable DASH fragment was produced."); }
                    await Task.Delay(40, startup).ConfigureAwait(false);
                }
                startup.ThrowIfCancellationRequested();
                state.Cancellation.Token.ThrowIfCancellationRequested();
                PlaybackMode = "DashStreaming";
                Status = "边缓存边播放：首个音画片段已就绪";
                return new Uri(new Uri(localUrl), state.Prefix + "stream.mp4").AbsoluteUri;
            }
            catch (OperationCanceledException) when (startup.IsCancellationRequested || caller.IsCancellationRequested || lifetime.IsCancellationRequested) { await StopProgressiveAsync().ConfigureAwait(false); throw; }
            catch
            {
                state.Cancellation.Cancel();
                try { await state.Producer.ConfigureAwait(false); } catch (Exception) { }
                try
                {
                    state.FallbackAttempted = true;
                    string cached = await CacheDashAsync(tracks, startup, DashMedia.MaxBytes - Interlocked.Read(ref state.Downloaded)).ConfigureAwait(false);
                    SetFallbackCache(state, cached);
                    PlaybackMode = "DashLocal";
                    Status = "就绪：DASH 已完整预缓存并回退兼容 MP4";
                    return new Uri(new Uri(localUrl), state.Prefix + "complete.mp4").AbsoluteUri;
                }
                catch { await StopProgressiveAsync().ConfigureAwait(false); throw; }
            }
        }

        private async Task ProduceAsync(ProgressiveState state)
        {
            try
            {
                var origin = new Uri(localUrl);
                Status = "正在读取 DASH 首部并生成首个可播片段";
                await BilibiliMediaTools.StreamRemuxAsync(new Uri(origin, state.Prefix + "video.m4s").AbsoluteUri,
                    new Uri(origin, state.Prefix + "audio.m4s").AbsoluteUri, state.Output, state.Cancellation.Token).ConfigureAwait(false);
                if (!HasPlayableFragment(state.Output) || new FileInfo(state.Output).Length > DashMedia.MaxBytes)
                    throw new InvalidOperationException("Invalid streaming output.");
                Status = "DASH 缓存完成；可继续播放或切换兼容 MP4";
            }
            catch (OperationCanceledException)
            {
                state.Error = "DASH 缓存已取消";
                DashMedia.DeleteDirectory(state.Directory);
                throw;
            }
            catch (Exception)
            {
                state.Error = state.Cancellation.IsCancellationRequested ? "DASH 缓存已取消" : "DASH 后台缓存失败";
                Status = state.Error;
                state.Cancellation.Cancel();
                DashMedia.DeleteDirectory(state.Directory);
                throw new InvalidOperationException(state.Error);
            }
        }

        private async Task StopProgressiveAsync()
        {
            var state = Interlocked.Exchange(ref progressive, null);
            if (state == null) return;
            state.Cancellation.Cancel();
            try { await state.Producer.ConfigureAwait(false); } catch (Exception) { }
            state.Cleanup.Dispose();
            state.FallbackCleanup.Dispose();
            if (state.LocalPath != null) DashMedia.DeleteDirectory(Path.GetDirectoryName(state.LocalPath)!);
            state.Cancellation.Dispose();
            DashMedia.DeleteDirectory(state.Directory);
        }

        private static void SetFallbackCache(ProgressiveState state, string cached)
        {
            state.LocalPath = cached;
            state.Local = true;
            state.Error = null;
            state.FallbackCleanup = state.Caller.Register(() => DashMedia.DeleteDirectory(Path.GetDirectoryName(cached)!));
        }

        /// <summary>Waits for the streaming cache and creates a distinct faststart MP4 URL without downloading again.</summary>
        public async Task<string> CompleteCacheAsync(CancellationToken token)
        {
            ThrowIfDisposed();
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
            linked.CancelAfter(TimeSpan.FromMinutes(20));
            await resolving.WaitAsync(linked.Token).ConfigureAwait(false);
            try
            {
                var state = Volatile.Read(ref progressive);
                if (state == null) return await CacheProxyAsync(linked.Token).ConfigureAwait(false);
                using var cancelProduction = linked.Token.Register(state.Cancellation.Cancel);
                if (state.Local && state.LocalPath != null) return new Uri(new Uri(localUrl), state.Prefix + "complete.mp4").AbsoluteUri;
                try { await state.Producer.WaitAsync(linked.Token).ConfigureAwait(false); }
                catch (Exception) when (!linked.IsCancellationRequested && !state.Caller.IsCancellationRequested && !state.FallbackAttempted)
                {
                    state.FallbackAttempted = true;
                    long remaining = DashMedia.MaxBytes - Interlocked.Read(ref state.Downloaded);
                    using var retry = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, state.Caller);
                    retry.CancelAfter(TimeSpan.FromMinutes(20));
                    string cached = await CacheDashAsync(state.Tracks, retry.Token, remaining).ConfigureAwait(false);
                    SetFallbackCache(state, cached);
                    PlaybackMode = "DashLocal";
                    Status = "就绪：DASH 已完整预缓存并回退兼容 MP4";
                    return new Uri(new Uri(localUrl), state.Prefix + "complete.mp4").AbsoluteUri;
                }
                state.Cancellation.Token.ThrowIfCancellationRequested();
                if (!state.Local)
                {
                    Status = "正在生成兼容 faststart MP4";
                    string output = Path.Combine(state.Directory, "complete.mp4");
                    using var conversion = CancellationTokenSource.CreateLinkedTokenSource(linked.Token, state.Cancellation.Token);
                    conversion.CancelAfter(TimeSpan.FromMinutes(5));
                    try
                    {
                        await BilibiliMediaTools.RemuxAsync(state.Output, state.Output, output, conversion.Token).ConfigureAwait(false);
                        if (new FileInfo(output).Length <= 0 || new FileInfo(output).Length > DashMedia.MaxBytes) throw new InvalidOperationException("Invalid completed output.");
                        state.LocalPath = output;
                        state.Local = true;
                    }
                    catch { try { File.Delete(output); } catch (IOException) { } throw; }
                }
                PlaybackMode = "DashLocal";
                Status = "就绪：DASH 已完整缓存并生成兼容 MP4";
                return new Uri(new Uri(localUrl), state.Prefix + "complete.mp4").AbsoluteUri;
            }
            catch (OperationCanceledException)
            {
                var state = Volatile.Read(ref progressive);
                if (state != null)
                {
                    state.Cancellation.Cancel();
                    try { await state.Producer.ConfigureAwait(false); } catch (Exception) { }
                    DashMedia.DeleteDirectory(state.Directory);
                    if (state.LocalPath != null) DashMedia.DeleteDirectory(Path.GetDirectoryName(state.LocalPath)!);
                }
                throw;
            }
            finally { resolving.Release(); }
        }

        private async Task<bool> ServeProgressiveAsync(ProxyRequest request, ProxyResponse response, string? range)
        {
            var state = Volatile.Read(ref progressive);
            if (state == null || !request.RawUrl.StartsWith(state.Prefix, StringComparison.Ordinal)) return false;
            if (request.RawUrl == state.Prefix + "video.m4s" || request.RawUrl == state.Prefix + "audio.m4s")
            {
                await ServeTrackAsync(state, request.RawUrl.EndsWith("video.m4s", StringComparison.Ordinal) ? state.Tracks.Video : state.Tracks.Audio, request, response, range).ConfigureAwait(false);
                return true;
            }
            if (request.RawUrl == state.Prefix + "complete.mp4" && state.LocalPath != null)
            { await ServeLocalAsync(state.LocalPath, request, response, range).ConfigureAwait(false); return true; }
            if (request.RawUrl != state.Prefix + "stream.mp4") { response.StatusCode = 404; return true; }
            state.Cancellation.Token.ThrowIfCancellationRequested();
            if (state.Producer.IsCompletedSuccessfully)
            { await ServeLocalAsync(state.Output, request, response, range).ConfigureAwait(false); return true; }
            // A growing representation has no final length: ignore Range and use a close-delimited 200.
            response.ContentType = "video/mp4";
            response.Headers["Accept-Ranges"] = "none";
            await response.WriteAsync(ReadOnlyMemory<byte>.Empty, state.Cancellation.Token).ConfigureAwait(false);
            if (request.HttpMethod == "HEAD") return true;
            using var input = new FileStream(state.Output, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 65536, true);
            byte[] buffer = new byte[65536];
            while (true)
            {
                // Observe completion before reading: the producer can append its final fragment
                // between an EOF read and a subsequent completion check. Drain that tail first.
                bool completed = state.Producer.IsCompleted;
                int count = await input.ReadAsync(buffer.AsMemory(), state.Cancellation.Token).ConfigureAwait(false);
                if (count != 0) await response.WriteAsync(buffer.AsMemory(0, count), state.Cancellation.Token).ConfigureAwait(false);
                else if (completed) { await state.Producer.ConfigureAwait(false); break; }
                else await Task.Delay(40, state.Cancellation.Token).ConfigureAwait(false);
            }
            return true;
        }

        private async Task ServeTrackAsync(ProgressiveState state, Uri uri, ProxyRequest request, ProxyResponse response, string? range)
        {
            if (!IsAllowedCdn(uri)) throw new InvalidOperationException("Untrusted DASH track.");
            using var remote = await SendMediaAsync(uri, request.HttpMethod == "HEAD" ? HttpMethod.Head : HttpMethod.Get, range, null, state.Cancellation.Token).ConfigureAwait(false);
            if (remote.StatusCode != HttpStatusCode.OK && remote.StatusCode != HttpStatusCode.PartialContent && remote.StatusCode != HttpStatusCode.RequestedRangeNotSatisfiable)
                throw new InvalidOperationException("DASH track request failed.");
            response.StatusCode = (int)remote.StatusCode;
            response.ContentType = "video/mp4";
            response.Headers["Accept-Ranges"] = "bytes";
            if (remote.Content.Headers.ContentRange != null) response.Headers["Content-Range"] = remote.Content.Headers.ContentRange.ToString();
            if (remote.Content.Headers.ContentLength is long length)
            {
                if (length > DashMedia.MaxBytes) throw new InvalidOperationException("DASH track exceeds budget.");
                response.ContentLength64 = length;
            }
            if (request.HttpMethod == "HEAD" || remote.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return;
            using var input = await remote.Content.ReadAsStreamAsync(state.Cancellation.Token).ConfigureAwait(false);
            byte[] buffer = new byte[65536];
            long actual = 0;
            while (true)
            {
                // Reserve before reading, so concurrent/repeated requests cannot exceed the aggregate ingress budget.
                int allowance;
                lock (state)
                {
                    allowance = (int)Math.Min(buffer.Length, DashMedia.MaxBytes - state.Downloaded);
                    if (allowance <= 0) { state.Cancellation.Cancel(); throw new InvalidOperationException("DASH ingress budget exhausted."); }
                    state.Downloaded += allowance;
                }
                int count;
                using var idle = CancellationTokenSource.CreateLinkedTokenSource(state.Cancellation.Token);
                idle.CancelAfter(TimeSpan.FromSeconds(30));
                try { count = await input.ReadAsync(buffer.AsMemory(0, allowance), idle.Token).ConfigureAwait(false); }
                catch { state.Cancellation.Cancel(); throw; } // Failed reads retain their reservations and terminate the producer.
                lock (state) state.Downloaded -= allowance - count;
                if (count == 0) break;
                actual += count;
                Status = "边缓存边播放：已读取 " + (state.Downloaded / 1048576.0).ToString("F1", CultureInfo.InvariantCulture) + " MiB / 2048 MiB";
                await response.WriteAsync(buffer.AsMemory(0, count), idle.Token).ConfigureAwait(false);
            }
            if (remote.Content.Headers.ContentLength is long expected && expected != actual) { state.Cancellation.Cancel(); throw new IOException("Incomplete DASH track."); }
        }

        private static bool HasPlayableFragment(string path)
        {
            if (!File.Exists(path)) return false;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                bool moov = false, moof = false;
                byte[] header = new byte[16];
                while (file.Length - file.Position >= 8)
                {
                    if (file.Read(header, 0, 8) != 8) return false;
                    ulong size = ((ulong)header[0] << 24) | ((ulong)header[1] << 16) | ((ulong)header[2] << 8) | header[3];
                    int headerSize = 8;
                    if (size == 1)
                    {
                        if (file.Read(header, 8, 8) != 8) return false;
                        size = 0; for (int i = 8; i < 16; i++) size = (size << 8) | header[i];
                        headerSize = 16;
                    }
                    if (size < (ulong)headerSize || size > (ulong)(file.Length - file.Position + headerSize)) return false;
                    string type = System.Text.Encoding.ASCII.GetString(header, 4, 4);
                    if (type == "moov") moov = true;
                    if (type == "moof") moof = true;
                    if (type == "mdat" && moov && moof && size > (ulong)headerSize) return true;
                    file.Position += (long)size - headerSize;
                }
                return false;
            }
            catch (IOException) { return false; }
        }
    }
}
