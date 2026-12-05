using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BilibiliScreenModule;
using Newtonsoft.Json.Linq;

static class DashChecks
{
    internal static async Task<int> RunAsync(bool metadataOnly)
    {
        int checks = 0;
        void Check(bool condition, string label) { if (!condition) throw new Exception("DASH: " + label); checks++; }
        var handler = new DashHandler();
        var selected = DashMedia.Select(JObject.Parse(handler.Dash), 64);
        Check(selected?.Quality == 64 && selected.Video.AbsolutePath == "/video64" && selected.Audio.AbsolutePath == "/aac", "highest bounded AVC and AAC; skips HEVC/AV1/FLAC");
        Check(DashMedia.Select(JObject.Parse(handler.Dash), 16)?.Quality == 16, "never exceed requested qn");
        Check(DashMedia.Select(JObject.Parse(handler.Dash), 1) == null, "no oversized quality fallback");
        string folder = "";
        int remuxCalls = 0;
        async Task Remux(string video, string audio, string output, CancellationToken token)
        {
            folder = Path.GetDirectoryName(video)!;
            Check(!video.Contains("http") && !audio.Contains("http"), "remux receives local files only");
            Check(await File.ReadAllTextAsync(video, token) == "0123456789" && await File.ReadAllTextAsync(audio, token) == "0123456789", "tracks fully downloaded before remux");
            Check(handler.ApiCookie && !handler.MediaCookie, "API session isolated from CDN");
            remuxCalls++;
            await File.WriteAllTextAsync(output, "0123456789", token);
        }
        using var source = new BilibiliSource(handler, !metadataOnly, Remux);
        source.SetSession("memory-secret");
        string local = await source.ResolveAsync("BV1xx411c7mD", 1, default);
        Check(remuxCalls == 1 && source.PlaybackMode == "DashLocal" && source.ActualQuality == 16, "default 480p cap selects available 360p rather than oversized 720p");
        Check(source.Status.Contains("完整预缓存") && !local.Contains("signature"), "safe cached status and URL");
        string playbackPath = source.GetPlaybackUrl(local);
        Check(Path.IsPathFullyQualified(playbackPath) && File.Exists(playbackPath) && await File.ReadAllTextAsync(playbackPath) == "0123456789", "sealed DASH opens directly as a native local path");
        Check(!File.Exists(Path.Combine(folder, "video.m4s")) && !File.Exists(Path.Combine(folder, "audio.m4s")), "raw tracks cleaned after remux");
        if (!metadataOnly)
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            foreach (var range in new[] { ("bytes=3-6", "3456", HttpStatusCode.PartialContent), ("bytes=-2", "89", HttpStatusCode.PartialContent), ("bytes=9-", "9", HttpStatusCode.PartialContent), ("bytes=20-", "", HttpStatusCode.RequestedRangeNotSatisfiable) })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, local);
                request.Headers.TryAddWithoutValidation("Range", range.Item1);
                using var response = await http.SendAsync(request);
                Check(response.StatusCode == range.Item3 && await response.Content.ReadAsStringAsync() == range.Item2, "local range " + range.Item1);
            }
            using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, local));
            Check(head.Content.Headers.ContentLength == 10 && (await head.Content.ReadAsByteArrayAsync()).Length == 0, "local HEAD");
            using var stale = new HttpRequestMessage(HttpMethod.Get, local);
            stale.Headers.Range = new RangeHeaderValue(3, 6);
            stale.Headers.TryAddWithoutValidation("If-Range", "\"old\"");
            using var complete = await http.SendAsync(stale);
            Check(complete.StatusCode == HttpStatusCode.OK && await complete.Content.ReadAsStringAsync() == "0123456789", "stale If-Range gets full file");
        }
        source.Dispose();
        await WaitDeleted(folder);
        Check(!Directory.Exists(folder), "dispose deletes cache");
        foreach (string mode in new[] { "oversize", "redirect", "truncated", "remux-fail" })
        {
            var failing = new DashHandler { Mode = mode };
            using var fallback = new BilibiliSource(failing, false, (v, a, o, ct) => throw new InvalidOperationException("safe fake failure"));
            await fallback.ResolveAsync("BV1xx411c7mD", 1, default);
            Check(fallback.PlaybackMode == "ProgressiveProxy", mode + " falls back to progressive");
            Check(!failing.Untrusted && !failing.MediaCookie, "redirect/header safety on fallback");
        }
        var proxyHandler = new DashHandler { VideoBytes = new byte[] { 0, 0, 0, 16, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0 } };
        using (var proxy = new BilibiliSource(proxyHandler, false, (v, a, o, ct) => throw new InvalidOperationException("force proxy")))
        {
            string url = await proxy.ResolveAsync("BV1xx411c7mD", 1, default);
            Check(proxy.CanCompleteCache && proxy.GetPlaybackUrl(url) == url, "proxy initially uses HTTP and offers fallback");
            string cachedUrl = await proxy.CompleteCacheAsync(default);
            string direct = proxy.GetPlaybackUrl(cachedUrl);
            Check(Path.IsPathFullyQualified(direct) && File.Exists(direct) && new FileInfo(direct).Length == 16, "proxy fallback yields complete native local MP4 path");
            Check(proxy.PlaybackMode == "Mp4Local" && !proxy.CanCompleteCache, "local fallback cannot loop after a second decoder error");
            Check(await proxy.CompleteCacheAsync(default) == cachedUrl, "completed fallback is idempotent");
            string cacheDirectory = Path.GetDirectoryName(direct)!;
            proxy.Dispose();
            await WaitDeleted(cacheDirectory);
            Check(!Directory.Exists(cacheDirectory), "proxy fallback cache removed on dispose");
        }
        foreach (string mode in new[] { "oversize", "truncated", "bad-header", "cancel" })
        {
            var bad = new DashHandler();
            using var proxy = new BilibiliSource(bad, false, (v, a, o, ct) => throw new InvalidOperationException("force proxy"));
            await proxy.ResolveAsync("BV1xx411c7mD", 1, default);
            bad.Mode = mode;
            using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            bool rejected = false;
            try { await proxy.CompleteCacheAsync(deadline.Token); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is OperationCanceledException) { rejected = true; }
            Check(rejected && proxy.PlaybackMode == "ProgressiveProxy", mode + " proxy cache is rejected without publishing a partial file");
        }
        foreach (string failureMode in new[] { "primary403", "primary-bad-header", "primary-truncated", "primary-timeout", "shared-budget", "all403" })
        {
            var retryHandler = new DashHandler { Backup = true, VideoBytes = new byte[] { 0, 0, 0, 16, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0 } };
            using var retrySource = new BilibiliSource(retryHandler, false, (v, a, o, ct) => throw new InvalidOperationException("force proxy"));
            await retrySource.ResolveAsync("BV1xx411c7mD", 1, default);
            retryHandler.Mode = failureMode;
            if (failureMode == "all403" || failureMode == "shared-budget")
            {
                try { await retrySource.CompleteCacheAsync(default); throw new Exception("all failed CDN attempts accepted"); }
                catch (InvalidOperationException ex)
                {
                    string reason = BilibiliSource.FailureSummary(ex);
                    Check(reason.Contains(failureMode == "all403" ? "403" : "额度") && reason.Contains("2个CDN") && !reason.Contains("signature"), "all CDN failures retain safe status and shared budget");
                }
                Check(retrySource.PlaybackMode == "ProgressiveProxy", "failed candidates never publish a local file");
            }
            else
            {
                string cached = await retrySource.CompleteCacheAsync(default);
                Check(File.ReadAllBytes(retrySource.GetPlaybackUrl(cached)).Length == 16, failureMode + " uses backup after cleaning failed attempt");
            }
            Check(retryHandler.BackupRequests == 1 && !retryHandler.MediaCookie && !retryHandler.Untrusted, "only trusted backup requested without credentials");
        }
        var cancelBackupHandler = new DashHandler { Backup = true };
        using (var cancelledBackup = new BilibiliSource(cancelBackupHandler, false, (v, a, o, ct) => throw new InvalidOperationException("force proxy")))
        {
            await cancelledBackup.ResolveAsync("BV1xx411c7mD", 1, default);
            cancelBackupHandler.Mode = "cancel";
            using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
            bool stopped = false;
            try { await cancelledBackup.CompleteCacheAsync(stop.Token); }
            catch (OperationCanceledException) { stopped = true; }
            Check(stopped && cancelBackupHandler.BackupRequests == 0 && cancelledBackup.PlaybackMode == "ProgressiveProxy", "external cancellation never requests backup or publishes file");
        }
        Check(!BilibiliSource.FailureSummary(new HttpRequestException("https://secret.test/?token=secret")).Contains("secret"), "network exception messages cannot leak signed URLs");
        string? originalRoot = BilibiliPaths.Root;
        string specialRoot = Path.Combine(AppContext.BaseDirectory, "Bili path 中文 %20 # " + Guid.NewGuid().ToString("N"), "PC Games");
        Directory.CreateDirectory(specialRoot);
        try
        {
            BilibiliPaths.Configure(() => specialRoot);
            foreach (bool proxyMode in new[] { false, true })
            {
                var specialHandler = new DashHandler { VideoBytes = new byte[] { 0, 0, 0, 16, 102, 116, 121, 112, 105, 115, 111, 109, 0, 0, 0, 0 } };
                using var special = new BilibiliSource(specialHandler, false, async (v, a, o, ct) =>
                {
                    if (proxyMode) throw new InvalidOperationException("force proxy");
                    await File.WriteAllTextAsync(o, "cached DASH", ct);
                });
                string url = await special.ResolveAsync("BV1xx411c7mD", 1, default);
                if (proxyMode)
                {
                    Check(special.GetPlaybackUrl(url) == url, "uncached HTTP address stays unchanged");
                    url = await special.CompleteCacheAsync(default);
                }
                string native = special.GetPlaybackUrl(url);
                Check(native.StartsWith(specialRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal), "original spaces, Unicode, percent and hash preserved");
                Check(!native.StartsWith("file:", StringComparison.OrdinalIgnoreCase) && File.Exists(native), "Unity receives an existing native filename, not escaped file URI");
                Check((await File.ReadAllBytesAsync(native)).Length > 0, "native playback path reads nonempty data without URI decoding");
            }
        }
        finally
        {
            BilibiliPaths.Configure(() => originalRoot);
            Directory.Delete(Path.GetDirectoryName(specialRoot)!, true);
        }
        var cancelHandler = new DashHandler { Mode = "cancel" };
        using var cancelledSource = new BilibiliSource(cancelHandler, false, Remux);
        using var cancellation = new CancellationTokenSource();
        Task pending = cancelledSource.ResolveAsync("BV1xx411c7mD", 1, cancellation.Token);
        await cancelHandler.MediaStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancellation.Cancel();
        try { await pending; throw new Exception("DASH cancellation ignored"); }
        catch (OperationCanceledException) { checks++; }
        Check(cancelledSource.PlaybackMode == "None", "cancel never triggers progressive fallback");
        var unloadHandler = new DashHandler { Mode = "cancel" };
        using var unload = new BilibiliSource(unloadHandler, false, Remux);
        Task unloading = unload.ResolveAsync("BV1xx411c7mD", 1, default);
        await unloadHandler.MediaStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        unload.Dispose();
        try { await unloading; throw new Exception("unload did not cancel download"); }
        catch (OperationCanceledException) { checks++; }
        string partialFolder = "";
        var remuxStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var duringRemux = new BilibiliSource(new DashHandler(), false, async (v, a, o, ct) =>
        {
            partialFolder = Path.GetDirectoryName(v)!;
            await File.WriteAllTextAsync(o, "partial", ct);
            remuxStarted.TrySetResult(true);
            await Task.Delay(Timeout.Infinite, ct);
        });
        Task remuxing = duringRemux.ResolveAsync("BV1xx411c7mD", 1, default);
        await remuxStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        duringRemux.Dispose();
        try { await remuxing; throw new Exception("unload did not cancel remux"); }
        catch (OperationCanceledException) { checks++; }
        Check(!Directory.Exists(partialFolder), "cancelled remux removes inputs and partial output");
        using var unavailable = new BilibiliSource(new DashHandler(), false);
        string prior = BilibiliMediaTools.FfmpegPath;
        try
        {
            BilibiliMediaTools.FfmpegPath = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".exe");
            Check(!unavailable.IsFfmpegAvailable && !await BilibiliMediaTools.CheckFfmpegAsync(), "missing tool detection");
            await unavailable.ResolveAsync("BV1xx411c7mD", 1, default);
            Check(unavailable.PlaybackMode == "ProgressiveProxy", "missing tool fallback");
        }
        finally { BilibiliMediaTools.FfmpegPath = prior; }
        return checks;
    }
    internal static async Task RunRealAsync(string executable)
    {
        string folder = Path.Combine(AppContext.BaseDirectory, "real-media-test", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        string prior = BilibiliMediaTools.FfmpegPath;
        BilibiliMediaTools.FfmpegPath = Path.GetFullPath(executable);
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        try
        {
            if (!await BilibiliMediaTools.CheckFfmpegAsync(timeout.Token)) throw new Exception("ffmpeg execution probe failed");
            string video = Path.Combine(folder, "video.mp4"), audio = Path.Combine(folder, "audio.m4a");
            await RunTool(new[] { "-y", "-f", "lavfi", "-i", "color=c=black:s=1920x1080:r=30", "-t", "2", "-an", "-c:v", "libx264", "-preset", "ultrafast", "-pix_fmt", "yuv420p", video }, timeout.Token);
            await RunTool(new[] { "-y", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "2", "-vn", "-c:a", "aac", audio }, timeout.Token);
            var handler = new DashHandler { VideoBytes = await File.ReadAllBytesAsync(video), AudioBytes = await File.ReadAllBytesAsync(audio) };
            using var source = new BilibiliSource(handler);
            string local = await source.ResolveAsync("BV1xx411c7mD", 1, timeout.Token);
            if (source.PlaybackMode != "DashLocal") throw new Exception("Real local remux fell back: " + source.Status);
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, local);
            request.Headers.Range = new RangeHeaderValue(0, 31);
            using var ranged = await http.SendAsync(request, timeout.Token);
            byte[] prefix = await ranged.Content.ReadAsByteArrayAsync(timeout.Token);
            if (ranged.StatusCode != HttpStatusCode.PartialContent || prefix.Length != 32 || Encoding.ASCII.GetString(prefix, 4, 4) != "ftyp") throw new Exception("Real remux Range/MP4 probe failed");
            string movie = Path.Combine(folder, "movie.mp4");
            await File.WriteAllBytesAsync(movie, await http.GetByteArrayAsync(local, timeout.Token), timeout.Token);
            string progress = await RunTool(new[] { "-v", "error", "-i", movie, "-map", "0:v:0", "-map", "0:a:0", "-progress", "pipe:1", "-f", "null", "-" }, timeout.Token);
            if (!progress.Contains("progress=end") || !progress.Contains("out_time_ms=200")) throw new Exception("Decoded audio/video duration was not two seconds");
            Console.WriteLine("PASS REAL FFMPEG: 2s AVC 1920x1080 + AAC; local downloads, copy remux, MP4 localhost 206/ftyp, decode both tracks and duration 2s.");
        }
        finally { BilibiliMediaTools.FfmpegPath = prior; DashMedia.DeleteDirectory(folder); }
    }
    static async Task<string> RunTool(string[] arguments, CancellationToken token)
    {
        var info = new System.Diagnostics.ProcessStartInfo(BilibiliMediaTools.FfmpegPath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in new[] { "-nostdin", "-hide_banner" }.Concat(arguments)) info.ArgumentList.Add(argument);
        using var process = System.Diagnostics.Process.Start(info)!;
        Task<string> stdout = process.StandardOutput.ReadToEndAsync(), stderr = process.StandardError.ReadToEndAsync();
        try { await process.WaitForExitAsync(token); }
        finally { if (!process.HasExited) { process.Kill(true); await process.WaitForExitAsync(); } }
        await stderr;
        if (process.ExitCode != 0) throw new Exception("Local ffmpeg fixture failed (output omitted).");
        return await stdout;
    }

    static async Task WaitDeleted(string folder)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (Directory.Exists(folder)) await Task.Delay(20, deadline.Token);
    }
    sealed class DashHandler : HttpMessageHandler
    {
        internal byte[]? VideoBytes, AudioBytes;
        internal string Mode = "ok";
        internal bool ApiCookie, MediaCookie, Untrusted, Backup;
        internal int BackupRequests;
        internal TaskCompletionSource<bool> MediaStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal string Dash => "{\"video\":[" + Video(80, 7, "avc1.640028", "video80") + "," + Video(64, 12, "hev1", "hevc") + "," + Video(64, 13, "av01", "av1") + "," + Video(64, 7, "avc1.640028", "video64") + "," + Video(16, 7, "avc1.640028", "video16") + "],\"audio\":[{\"codecs\":\"flac\",\"bandwidth\":999999,\"baseUrl\":\"https://a.bilivideo.com/flac\"},{\"codecs\":\"mp4a.40.2\",\"bandwidth\":128000,\"base_url\":\"https://evil.test/signature\",\"backup_url\":[\"https://a.bilivideo.com/aac?sign=signature\"]}]}";
        static string Video(int qn, int codec, string name, string path) => $"{{\"id\":{qn},\"codecid\":{codec},\"codecs\":\"{name}\",\"baseUrl\":\"https://a.bilivideo.com/{path}?sign=signature\"}}";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "api.bilibili.com")
            {
                ApiCookie |= request.Headers.Contains("Cookie");
                if (request.RequestUri.AbsolutePath.EndsWith("view")) return Json("{\"pages\":[{\"cid\":42}]}");
                if (request.RequestUri.Query.Contains("fnval=16")) return Json("{\"dash\":" + Dash + "}");
                return Json("{\"format\":\"mp4\",\"video_codecid\":7,\"quality\":32,\"durl\":[{\"url\":\"https://a.bilivideo.com/progressive?sign=signature\"" + (Backup ? ",\"backup_url\":[\"https://evil.test/signature\",\"https://b.bilivideo.com/backup?sign=signature\"]" : "") + "}]}");
            }
            MediaCookie |= request.Headers.Contains("Cookie") || request.Headers.Contains("Authorization");
            Untrusted |= !BilibiliSource.IsAllowedCdn(request.RequestUri);
            MediaStarted.TrySetResult(true);
            bool backup = request.RequestUri.AbsolutePath == "/backup";
            bool primary = request.RequestUri.AbsolutePath == "/progressive";
            if (backup) BackupRequests++;
            if (Mode == "all403" || (primary && Mode == "primary403")) return new HttpResponseMessage(HttpStatusCode.Forbidden);
            if (primary && Mode == "primary-timeout") throw new OperationCanceledException();
            if (primary && (Mode == "primary-bad-header" || Mode == "shared-budget")) return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not an mp4, secret signature") };
            if (backup && Mode == "shared-budget")
            {
                var overBudget = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1 }) };
                overBudget.Content.Headers.ContentLength = DashMedia.MaxBytes - 1;
                return overBudget;
            }
            if (primary && Mode == "primary-truncated")
            {
                var truncated = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(new byte[] { 1, 2, 3 }) };
                truncated.Content.Headers.ContentLength = 20;
                return truncated;
            }
            if (Mode == "cancel") await Task.Delay(Timeout.Infinite, token);
            if (Mode == "redirect") { var redirect = new HttpResponseMessage(HttpStatusCode.Redirect); redirect.Headers.Location = new Uri("https://evil.test/signature"); return redirect; }
            var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent((request.RequestUri.AbsolutePath == "/aac" ? AudioBytes : VideoBytes) ?? Encoding.ASCII.GetBytes("0123456789")) };
            if (Mode == "oversize") response.Content.Headers.ContentLength = DashMedia.MaxBytes + 1;
            if (Mode == "truncated") response.Content.Headers.ContentLength = 20;
            return response;
        }
        static HttpResponseMessage Json(string data) => new(HttpStatusCode.OK) { Content = new StringContent("{\"code\":0,\"data\":" + data + "}") };
    }
}
