using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using BilibiliScreenModule;

static class ProgressiveChecks
{
    internal static async Task RunAsync(string ffmpeg)
    {
        BilibiliMediaTools.FfmpegPath = Path.GetFullPath(ffmpeg);
        string directory = Path.Combine(AppContext.BaseDirectory, "progressive-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        async Task Ffmpeg(params string[] arguments)
        {
            var start = new ProcessStartInfo(ffmpeg) { UseShellExecute = false, RedirectStandardError = true };
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            using var process = Process.Start(start)!;
            Task<string> error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await process.WaitForExitAsync(timeout.Token);
            if (process.ExitCode != 0) throw new Exception("ffmpeg fixture/decode failed: " + await error);
        }
        void Check(bool condition, string label) { if (!condition) throw new Exception(label); Console.WriteLine("PASS progressive: " + label); }
        try
        {
            string video = Path.Combine(directory, "video.mp4"), audio = Path.Combine(directory, "audio.mp4");
            await Ffmpeg("-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=640x360:rate=30", "-t", "24", "-c:v", "libx264", "-preset", "ultrafast", "-b:v", "1500k", "-g", "30", "-an", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-frag_duration", "2000000", video);
            await Ffmpeg("-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000", "-t", "24", "-c:a", "aac", "-b:a", "128k", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-frag_duration", "2000000", audio);
            byte[] v = await File.ReadAllBytesAsync(video), a = await File.ReadAllBytesAsync(audio);
            using var handler = new ThrottledHandler(v, a);
            using var source = new BilibiliSource(handler);
            source.SetSession("test-session");
            using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(90));
            string url = await source.ResolveAsync("BV1xx411c7mD", 1, cancellation.Token);
            Check(source.PlaybackMode == "DashStreaming" && source.IsStreaming, "resolve returns streaming mode");
            Check(!source.IsCacheComplete && handler.Bytes < v.Length + a.Length, "resolve occurs before upstream completes");
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Range = new RangeHeaderValue(0, 100);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation.Token);
            Check(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength == null && response.Content.Headers.ContentRange == null, "growing Range returns close-delimited 200 without fabricated length");
            string snapshot = Path.Combine(directory, "first.mp4");
            using (var content = await response.Content.ReadAsStreamAsync(cancellation.Token))
            using (var output = File.Create(snapshot))
            {
                byte[] buffer = new byte[65536];
                // Read enough for the first complete 2s fragment while CDN remains throttled.
                for (int i = 0; i < 16; i++)
                {
                    int read = await content.ReadAsync(buffer, cancellation.Token);
                    if (read == 0) break;
                    await output.WriteAsync(buffer.AsMemory(0, read), cancellation.Token);
                    if (output.Length > 500000) break;
                }
            }
            await Ffmpeg("-hide_banner", "-loglevel", "error", "-i", snapshot, "-t", "0.5", "-map", "0:v:0", "-map", "0:a:0", "-f", "null", "-");
            Check(!source.IsCacheComplete, "video and audio decode while CDN still incomplete");
            Check(handler.RangeSeen && handler.ApiCookie && !handler.MediaCookie, "Range forwarding and API/CDN cookie isolation");
            using var denied = await http.GetAsync(url.Replace(new Uri(url).AbsolutePath.Split('/')[1], new string('0', 64)));
            Check(denied.StatusCode == HttpStatusCode.NotFound, "wrong route token rejected");
            using var hostRequest = new HttpRequestMessage(HttpMethod.Get, url);
            hostRequest.Headers.Host = "evil.test";
            using var badHost = await http.SendAsync(hostRequest);
            Check(badHost.StatusCode == HttpStatusCode.NotFound, "wrong Host rejected");
            string complete = await source.CompleteCacheAsync(cancellation.Token);
            Check(complete != url && source.PlaybackMode == "DashLocal" && !source.IsStreaming, "faststart fallback has distinct URL and local mode");
            using var rangeRequest = new HttpRequestMessage(HttpMethod.Get, complete);
            rangeRequest.Headers.Range = new RangeHeaderValue(0, 31);
            using var ranged = await http.SendAsync(rangeRequest);
            Check(ranged.StatusCode == HttpStatusCode.PartialContent && (await ranged.Content.ReadAsByteArrayAsync()).Length == 32, "completed output supports exact Range");
            foreach (bool fail in new[] { false, true })
            {
                using var faultHandler = new ThrottledHandler(v, a) { Fail = fail };
                using var faultSource = new BilibiliSource(faultHandler);
                using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(60));
                string faultUrl = await faultSource.ResolveAsync("BV1xx411c7mD", 1, cancel.Token);
                string id = new Uri(faultUrl).AbsolutePath.Split('/')[2];
                string cache = Path.Combine(BilibiliPaths.DataDirectory!, "cache", id);
                if (!fail) cancel.Cancel();
                else faultHandler.TriggerFailure = true;
                for (int i = 0; i < 200 && Directory.Exists(cache); i++) await Task.Delay(50);
                Check(!Directory.Exists(cache), fail ? "upstream failure kills producer and cleans cache" : "caller cancellation after resolve kills producer and cleans cache");
                if (fail)
                {
                    faultHandler.Fail = false;
                    string recovered = await faultSource.CompleteCacheAsync(cancel.Token);
                    Check(recovered != faultUrl && faultSource.PlaybackMode == "DashLocal" && faultSource.StreamError == null, "failed producer retries full cache with remaining ingress budget");
                    using var recoveredRequest = new HttpRequestMessage(HttpMethod.Get, recovered);
                    recoveredRequest.Headers.Range = new RangeHeaderValue(0, 31);
                    using var recoveredResponse = await http.SendAsync(recoveredRequest);
                    Check(recoveredResponse.StatusCode == HttpStatusCode.PartialContent, "recovered generation route serves full cache");
                }
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    sealed class ThrottledHandler : HttpMessageHandler
    {
        readonly byte[] video, audio;
        internal long Bytes;
        internal bool ApiCookie, MediaCookie, RangeSeen, Fail, TriggerFailure;
        internal ThrottledHandler(byte[] video, byte[] audio) { this.video = video; this.audio = audio; }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (request.RequestUri!.Host == "api.bilibili.com")
            {
                ApiCookie |= request.Headers.Contains("Cookie");
                string data = request.RequestUri.AbsolutePath.Contains("/view") ? "{\"title\":\"fixture\",\"pages\":[{\"cid\":1}]}" : "{\"dash\":{\"video\":[{\"id\":64,\"codecid\":7,\"codecs\":\"avc1\",\"baseUrl\":\"https://cdn.bilivideo.com/video\"}],\"audio\":[{\"codecs\":\"mp4a.40.2\",\"baseUrl\":\"https://cdn.bilivideo.com/audio\"}]}}";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"code\":0,\"data\":" + data + "}") });
            }
            MediaCookie |= request.Headers.Contains("Cookie");
            byte[] dataBytes = request.RequestUri.AbsolutePath == "/video" ? video : audio;
            long start = 0, end = dataBytes.Length - 1;
            var range = request.Headers.Range?.Ranges.Single();
            if (range != null) { RangeSeen = true; start = range.From ?? Math.Max(0, dataBytes.Length - range.To!.Value); end = Math.Min(end, range.To ?? end); }
            if (start >= dataBytes.Length) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable));
            var content = new StreamContent(new SlowStream(this, dataBytes, (int)start, (int)(end + 1)));
            content.Headers.ContentLength = end - start + 1;
            if (range != null) content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, dataBytes.Length);
            return Task.FromResult(new HttpResponseMessage(range == null ? HttpStatusCode.OK : HttpStatusCode.PartialContent) { Content = content });
        }
        sealed class SlowStream : Stream
        {
            readonly ThrottledHandler owner; readonly byte[] data; readonly int end; int position;
            internal SlowStream(ThrottledHandler owner, byte[] data, int start, int end) { this.owner = owner; this.data = data; position = start; this.end = end; }
            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
            {
                await Task.Delay(60, token);
                if (owner.Fail && owner.TriggerFailure) throw new IOException("fixture upstream failure");
                int count = Math.Min(Math.Min(buffer.Length, 8192), end - position);
                data.AsMemory(position, count).CopyTo(buffer); position += count; Interlocked.Add(ref owner.Bytes, count); return count;
            }
            public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer.AsMemory(offset, count)).AsTask().GetAwaiter().GetResult();
            public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException(); public override long Position { get => position; set => throw new NotSupportedException(); }
            public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }
    }
}
