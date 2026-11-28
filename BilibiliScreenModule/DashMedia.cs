using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace BilibiliScreenModule
{
    /// <summary>Local client tool configuration. Never persisted or transferred by the module.</summary>
    public static class BilibiliMediaTools
    {
        private static string? ffmpegPath;
        public static string FfmpegPath
        {
            get => Volatile.Read(ref ffmpegPath) ?? (BilibiliPaths.DataDirectory is string directory ? Path.Combine(directory, "ffmpeg.exe") : "");
            set
            {
                if (string.IsNullOrWhiteSpace(value) || !Path.IsPathFullyQualified(value)) throw new ArgumentException("An absolute local ffmpeg path is required.");
                Volatile.Write(ref ffmpegPath, Path.GetFullPath(value));
            }
        }
        public static bool IsFfmpegAvailable => File.Exists(FfmpegPath);

        /// <summary>Checks that the configured executable starts as ffmpeg. Output is deliberately discarded.</summary>
        public static async Task<bool> CheckFfmpegAsync(CancellationToken token = default)
        {
            if (!IsFfmpegAvailable) return false;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            try
            {
                var info = CreateStartInfo();
                info.ArgumentList.Add("-version");
                await RunAsync(info, timeout.Token).ConfigureAwait(false);
                return true;
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception || ex is InvalidOperationException || ex is IOException) { return false; }
        }
        private static ProcessStartInfo CreateStartInfo() => new ProcessStartInfo
        {
            FileName = FfmpegPath, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true
        };
        internal static async Task RemuxAsync(string video, string audio, string output, CancellationToken token)
        {
            var info = CreateStartInfo();
            foreach (string argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-protocol_whitelist", "file", "-i", Path.GetFullPath(video), "-protocol_whitelist", "file", "-i", Path.GetFullPath(audio), "-map", "0:v:0", "-map", "1:a:0", "-c", "copy", "-movflags", "+faststart", "-f", "mp4", Path.GetFullPath(output) })
                info.ArgumentList.Add(argument);
            await RunAsync(info, token, output).ConfigureAwait(false);
        }
        /// <summary>
        /// Remuxes the private range server's two tracks into a growing fragmented MP4.
        /// The initial empty moov has no duration; callers must account for player/seek support.
        /// No total deadline is applied: source inactivity is managed by the range server.
        /// </summary>
        internal static async Task StreamRemuxAsync(string videoLoopback, string audioLoopback, string output, CancellationToken token)
        {
            // Match the raw URL, not just Uri.IsLoopback: reject aliases, credentials, queries,
            // escaped paths and arbitrary local services. Both tracks belong to one capability.
            const string route = @"\Ahttp://127\.0\.0\.1:([0-9]{1,5})/([0-9a-fA-F]{64})/([0-9a-fA-F]{32})/";
            if (videoLoopback == null || audioLoopback == null)
                throw new ArgumentException("Private loopback track URLs from the same source are required.");
            var video = System.Text.RegularExpressions.Regex.Match(videoLoopback, route + @"video\.m4s\z");
            var audio = System.Text.RegularExpressions.Regex.Match(audioLoopback, route + @"audio\.m4s\z");
            if (!video.Success || !audio.Success
                || !int.TryParse(video.Groups[1].Value, out int port) || port < 1 || port > 65535
                || !string.Equals(video.Groups[1].Value, audio.Groups[1].Value, StringComparison.Ordinal)
                || !string.Equals(video.Groups[2].Value, audio.Groups[2].Value, StringComparison.Ordinal)
                || !string.Equals(video.Groups[3].Value, audio.Groups[3].Value, StringComparison.Ordinal))
                throw new ArgumentException("Private loopback track URLs from the same source are required.");

            string destination = Path.GetFullPath(output);
            var info = CreateStartInfo();
            foreach (string argument in new[] {
                "-nostdin", "-hide_banner", "-loglevel", "error", "-y",
                "-protocol_whitelist", "file,http,tcp", "-f", "mp4", "-i", videoLoopback,
                "-protocol_whitelist", "file,http,tcp", "-f", "mp4", "-i", audioLoopback,
                "-map", "0:v:0", "-map", "1:a:0", "-c", "copy",
                // Copying packets cannot insert keyframes. frag_duration may split at a sample
                // boundary; seeking/decoding a fragment still needs a preceding sync sample.
                "-movflags", "+empty_moov+frag_keyframe+default_base_moof",
                "-frag_duration", "2000000", "-flush_packets", "1",
                "-f", "mp4", destination })
                info.ArgumentList.Add(argument);
            await RunAsync(info, token, destination).ConfigureAwait(false);
        }
        private static async Task RunAsync(ProcessStartInfo info, CancellationToken token, string? boundedOutput = null)
        {
            token.ThrowIfCancellationRequested();
            using var process = new Process { StartInfo = info };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("Unable to start local ffmpeg.");
                // Drain streams without collecting ffmpeg output (paths and media metadata stay private).
                Task stdout = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
                Task stderr = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
                try
                {
                    Task exited = process.WaitForExitAsync(token);
                    while (!exited.IsCompleted)
                    {
                        if (boundedOutput != null && File.Exists(boundedOutput) && new FileInfo(boundedOutput).Length > DashMedia.MaxBytes)
                            throw new InvalidOperationException("Local remux exceeded the 2 GiB output limit.");
                        await Task.WhenAny(exited, Task.Delay(100, token)).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                    }
                    await exited.ConfigureAwait(false);
                    if (boundedOutput != null && new FileInfo(boundedOutput).Length > DashMedia.MaxBytes)
                        throw new InvalidOperationException("Local remux exceeded the 2 GiB output limit.");
                    await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                }
                finally
                {
                    if (!process.HasExited)
                    {
                        try { process.Kill(true); } catch (InvalidOperationException) { }
                        await process.WaitForExitAsync().ConfigureAwait(false);
                    }
                    await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                }
                if (process.ExitCode != 0) throw new InvalidOperationException("Local ffmpeg remux failed.");
            }
            catch (System.ComponentModel.Win32Exception) { throw new InvalidOperationException("Local ffmpeg could not be executed."); }
        }
    }

    internal sealed class DashMedia
    {
        internal const long MaxBytes = 2L * 1024 * 1024 * 1024;
        internal readonly Uri Video, Audio;
        internal readonly int Quality;
        private DashMedia(Uri video, Uri audio, int quality) { Video = video; Audio = audio; Quality = quality; }
        internal static DashMedia? Select(JObject? dash, int requested)
        {
            if (dash == null) return null;
            var videos = (dash["video"] as JArray)?.OfType<JObject>()
                .Where(x => x["id"]?.Value<int>() > 0 && x["id"]!.Value<int>() <= requested
                    && x["codecid"]?.Value<int>() == 7
                    && (x["codecs"]?.Value<string>() ?? "avc1").StartsWith("avc", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x["id"]!.Value<int>()).ThenByDescending(x => x["bandwidth"]?.Value<long>() ?? 0);
            var audios = (dash["audio"] as JArray)?.OfType<JObject>()
                .Where(x => (x["codecs"]?.Value<string>() ?? "").StartsWith("mp4a.40.", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(x => x["bandwidth"]?.Value<long>() ?? 0);
            if (videos == null || audios == null) return null;
            foreach (var video in videos)
                foreach (var audio in audios)
                {
                    Uri? v = Address(video), a = Address(audio);
                    if (v != null && a != null) return new DashMedia(v, a, video["id"]!.Value<int>());
                }
            return null;
        }
        private static Uri? Address(JObject track)
        {
            var addresses = new System.Collections.Generic.List<string?> { track["baseUrl"]?.Value<string>(), track["base_url"]?.Value<string>() };
            foreach (string key in new[] { "backupUrl", "backup_url" })
                if (track[key] is JArray backups) addresses.AddRange(backups.Where(x => x.Type == JTokenType.String).Select(x => x.Value<string>()));
            foreach (string? address in addresses)
                if (Uri.TryCreate(address, UriKind.Absolute, out var uri) && BilibiliSource.IsAllowedCdn(uri)) return uri;
            return null;
        }
        internal static void DeleteDirectory(string path)
        {
            try { if (Directory.Exists(path)) Directory.Delete(path, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
