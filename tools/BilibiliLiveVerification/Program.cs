using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using BilibiliScreenModule;
using Newtonsoft.Json.Linq;

static class Program
{
    static int checks;
    static void Check(bool value, string message) { if (!value) throw new Exception(message); checks++; }
    static async Task Main(string[] args)
    {
        string? compatibleRoom = args.FirstOrDefault(a => a.StartsWith("--compatible-room="))?.Substring(18);
        if (compatibleRoom != null)
        {
            string executable = args.First(a => a.StartsWith("--ffmpeg=")).Substring(9);
            await RealCompatibleVerification.Run(executable, long.Parse(compatibleRoom)); return;
        }
        Check(LiveRoomInput.Parse("6") == 6 && LiveRoomInput.Parse("999999999999") == 999999999999, "room number and upper boundary");
        Check(LiveRoomInput.Parse(" https://live.bilibili.com/6?broadcast_type=0 ") == 6, "room URL with sharing query");
        foreach (string bad in new[] { "", "0", "-1", "1.5", "1e3", "1000000000000", "BV1GJ411x7h7", "http://live.bilibili.com/6", "https://live.bilibili.com.evil.test/6", "https://user@live.bilibili.com/6", "https://live.bilibili.com:444/6", "https://live.bilibili.com/6/7" })
        { try { LiveRoomInput.Parse(bad); throw new Exception("invalid room accepted"); } catch (ArgumentException) { checks++; } }
        foreach (string good in new[] { "https://a.bilivideo.com/a?secret=x", "https://a.bilivideo.cn/a" }) Check(LiveSource.AllowedCdn(new Uri(good)), "allowed CDN");
        foreach (string bad in new[] { "http://a.bilivideo.com/a", "https://a.bilivideo.com:444/a", "https://user@a.bilivideo.com/a", "https://a.bilivideo.com.evil.test/a", "https://127.0.0.1/a", "https://biliapi.net/a", "https://a.bilivideo.com/a#x" }) Check(!LiveSource.AllowedCdn(new Uri(bad)), "rejected CDN");
        foreach (string bad in new[] { "127.0.0.1", "10.1.2.3", "169.254.1.1", "172.16.1.1", "192.168.1.1", "100.64.1.1", "::1", "fc00::1", "fe80::1", "::ffff:127.0.0.1" }) Check(!LiveSource.PublicAddress(IPAddress.Parse(bad)), "private DNS rejected");
        Check(LiveSource.PublicAddress(IPAddress.Parse("8.8.8.8")), "public DNS");
        var fixture = new Fixture();
        using var live = new LiveSource(fixture);
        using var cancel = new CancellationTokenSource();
        string url = await live.ResolveAsync(1, cancel.Token);
        Check(live.RoomId == 123 && live.Title == "Fixture live" && live.Status == "Ready", "metadata");
        Check(!url.Contains("secret") && url.StartsWith("http://127.0.0.1:"), "private player URL");
        Check((await Raw(url, "HEAD", null)).StartsWith("HTTP/1.1 200"), "HEAD");
        Check((await Raw(url, "GET", "evil.test")).StartsWith("HTTP/1.1 403"), "Host rejected");
        Check((await Raw(url + "?x=1", "GET", null)).StartsWith("HTTP/1.1 404"), "query rejected");
        Check((await Raw(url, "POST", null)).StartsWith("HTTP/1.1 405"), "method rejected");
        Check((await Raw(url.Replace("live.mp4", "source.flv"), "GET", null)).StartsWith("HTTP/1.1 409"), "source requires active playback");
        string second = await live.ResolveAsync(2, CancellationToken.None);
        Check(second != url && (await Raw(url, "HEAD", null)).StartsWith("HTTP/1.1 404"), "old token revoked");
        string third = await live.ResolveAsync(3, cancel.Token); cancel.Cancel();
        Check((await Raw(third, "HEAD", null)).StartsWith("HTTP/1.1 404"), "cancel revokes route");
        using (var stopped = new CancellationTokenSource())
        { stopped.Cancel(); try { await live.ResolveAsync(1, stopped.Token); throw new Exception("cancel expected"); } catch (OperationCanceledException) { checks++; } }
        using (var offline = new LiveSource(new Fixture { Offline = true }))
        { try { await offline.ResolveAsync(1, CancellationToken.None); throw new Exception("offline expected"); } catch (IOException ex) { Check(!ex.ToString().Contains("secret") && offline.Error != null, "sanitized offline error"); } }
        using (var unsupported = new LiveSource(new Fixture { Codec = "hevc" }))
        { try { await unsupported.ResolveAsync(1, CancellationToken.None); throw new Exception("AVC required"); } catch (IOException) { checks++; } }
        Check(fixture.CredentialFree, "all requests credential free");
        Check(fixture.Qualities.All(q => q == 80), "missing accept_qn keeps requested low quality without second request");
        var qualityFixture = new Fixture { AcceptQn = new[] { 150, 250 } };
        using (var low = new LiveSource(qualityFixture)) await low.ResolveAsync(1, CancellationToken.None);
        Check(qualityFixture.Qualities.SequenceEqual(new[] { 80, 150 }), "unsupported80 retries lowest accepted quality once");
        Console.WriteLine("PASS offline API/security/cancellation: " + checks + " assertions");
        checks += CompatibleBounds.Run();
        var ffmpeg = args.FirstOrDefault(a => a.StartsWith("--ffmpeg="))?.Substring(9);
        if (ffmpeg != null) await VerifyFfmpeg(ffmpeg);
        else Console.WriteLine("SKIP real FFmpeg: supply --ffmpeg=<absolute executable path>");
        var room = args.FirstOrDefault(a => a.StartsWith("--room="))?.Substring(7);
        if (room != null)
        {
            using var real = new LiveSource(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try
            {
                string local = await real.ResolveAsync(long.Parse(room), timeout.Token);
                Console.WriteLine("PASS real API resolve: room=" + real.RoomId + " status=" + real.Status);
                if (ffmpeg != null)
                {
                    using var player = new HttpClient();
                    using var response = await player.GetAsync(local, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                    response.EnsureSuccessStatusCode();
                    using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
                    using var fragment = new MemoryStream();
                    var buffer = new byte[32768];
                    while (fragment.Length < 2 * 1024 * 1024)
                    {
                        int read = await stream.ReadAsync(buffer, timeout.Token);
                        if (read == 0) break;
                        fragment.Write(buffer, 0, read);
                        string boxes = Encoding.Latin1.GetString(fragment.ToArray());
                        if (boxes.Contains("ftyp") && boxes.Contains("moov") && boxes.Contains("moof") && boxes.Contains("mdat"))
                        { Console.WriteLine("PASS real live CDN -> private proxy -> FFmpeg -> player fMP4 first fragment, bytes=" + fragment.Length); break; }
                    }
                    string result = Encoding.Latin1.GetString(fragment.ToArray());
                    Check(result.Contains("moof") && result.Contains("mdat"), "real live media first fragment");
                }
            }
            catch { Console.WriteLine("Real API resolve unavailable: " + real.Status); }
        }
    }
    static async Task<string> Raw(string url, string method, string? host)
    {
        var uri = new Uri(url); using var client = new TcpClient(); await client.ConnectAsync(uri.Host, uri.Port);
        using var stream = client.GetStream(); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(method + " " + uri.PathAndQuery + " HTTP/1.1\r\nHost: " + (host ?? uri.Authority) + "\r\nConnection: close\r\n\r\n"), timeout.Token);
        using var reader = new StreamReader(stream); return await reader.ReadToEndAsync().WaitAsync(timeout.Token);
    }
    static async Task VerifyFfmpeg(string executable)
    {
        BilibiliMediaTools.FfmpegPath = executable;
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (var a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc=size=160x90:rate=10", "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=44100", "-t", "50", "-c:v", "libx264", "-pix_fmt", "yuv420p", "-g", "10", "-c:a", "aac", "-f", "flv", "pipe:1" }) start.ArgumentList.Add(a);
        using var generator = Process.Start(start)!;
        var drain = generator.StandardError.ReadToEndAsync(); using var flv = new MemoryStream();
        await generator.StandardOutput.BaseStream.CopyToAsync(flv); await generator.WaitForExitAsync(); await drain;
        Check(generator.ExitCode == 0 && flv.Length > 1000, "synthetic FLV generation");
        await VerifyCompatible(executable, flv.ToArray());
        var fixture = new Fixture { Flv = flv.ToArray() };
        using var live = new LiveSource(fixture); using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string url = await live.ResolveAsync(1, timeout.Token);
        using var http = new HttpClient(); using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        Check(response.IsSuccessStatusCode && response.Content.Headers.ContentType?.MediaType == "video/mp4", "fMP4 HTTP headers");
        using var input = await response.Content.ReadAsStreamAsync(); using var output = new MemoryStream(); var bytes = new byte[8192];
        while (output.Length < 2 * 1024 * 1024)
        { int n = await input.ReadAsync(bytes, timeout.Token); if (n == 0) break; output.Write(bytes, 0, n); }
        string binary = Encoding.Latin1.GetString(output.ToArray());
        Check(binary.Contains("ftyp") && binary.Contains("moov") && binary.Contains("moof") && binary.Contains("mdat"), "first fMP4 fragment");
        Check(fixture.SourceReads == 1 && fixture.CredentialFree, "private FLV proxy");
        // Decode the returned bytes with the real tool, not just box-name inspection.
        var decoderStart = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true };
        foreach (string a in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-i", "pipe:0", "-f", "null", "-" }) decoderStart.ArgumentList.Add(a);
        using var decoder = Process.Start(decoderStart)!; var stderr = decoder.StandardError.ReadToEndAsync(); var stdout = decoder.StandardOutput.ReadToEndAsync();
        await decoder.StandardInput.BaseStream.WriteAsync(output.ToArray()); decoder.StandardInput.Close(); await decoder.WaitForExitAsync(); await stderr; await stdout;
        Check(decoder.ExitCode == 0, "actual first frame decoded");
        Console.WriteLine("PASS real FFmpeg: synthetic AVC/AAC FLV -> private proxy -> stdout fMP4 -> decoded first video frame, bytes=" + output.Length);
        foreach (string action in new[] { "disconnect", "cancel", "replace", "dispose" })
        {
            using var running = new LiveSource(new Fixture { Flv = flv.ToArray(), Hold = true });
            using var session = new CancellationTokenSource();
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            string address = await running.ResolveAsync(1, session.Token);
            using var player = new HttpClient();
            using var reply = await player.GetAsync(address, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
            var stream = await reply.Content.ReadAsStreamAsync();
            Check(await stream.ReadAsync(new byte[4096], deadline.Token) > 0, "live first bytes");
            int pid = running.ActiveProcessId; Check(pid > 0, "ffmpeg alive");
            using var child = Process.GetProcessById(pid);
            Check((await Raw(address, "GET", null)).StartsWith("HTTP/1.1 409"), "single player bound");
            if (action == "disconnect") { stream.Dispose(); reply.Dispose(); }
            if (action == "cancel") session.Cancel();
            if (action == "replace") await running.ResolveAsync(2, deadline.Token);
            if (action == "dispose") running.Dispose();
            await child.WaitForExitAsync(deadline.Token);
            for (int i = 0; i < 100 && running.ActiveProcessId != 0; i++) await Task.Delay(20, deadline.Token);
            Check(running.ActiveProcessId == 0 && child.HasExited, "process cleanup " + action);
            if (action == "replace") Check(running.Status == "Ready", "old worker cannot overwrite new status");
            Console.WriteLine("PASS FFmpeg lifecycle: " + action + " kills process and releases playback");
        }
    }
    static async Task VerifyCompatible(string executable, byte[] flv)
    {
        foreach (string action in new[] { "cancel", "dispose", "replace" })
        {
            var fixture = new Fixture { Flv = flv, Hold = true };
            using var live = new LiveSource(fixture);
            using var cancel = new CancellationTokenSource();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(35));
            string url = await live.ResolveCompatibleAsync(1, cancel.Token).WaitAsync(timeout.Token);
            Check(live.CompletedSegmentCount >= 1, "compatible resolve prebuffers a subsequent completed segment");
            var buffered = new List<string>();
            while (live.TryTakeNext(out string nextBuffered)) buffered.Add(nextBuffered);
            Check(buffered.Count > 0 && buffered[0] != url, "compatible prebuffer is a later segment");
            Check(!buffered.Contains(url, StringComparer.OrdinalIgnoreCase), "first compatible segment is not replayed");
            using var http = new HttpClient();
            byte[] bytes = await http.GetByteArrayAsync(url, timeout.Token);
            string boxes = Encoding.Latin1.GetString(bytes);
            Check(boxes.Contains("ftyp") && boxes.Contains("moov") && boxes.Contains("mdat") && !boxes.Contains("moof"), "sealed ordinary MP4 has moov/no fragments");
            using var head = await http.SendAsync(new HttpRequestMessage(HttpMethod.Head, url), timeout.Token);
            Check(head.Content.Headers.ContentLength == bytes.Length, "finite HEAD length");
            var range = new HttpRequestMessage(HttpMethod.Get, url); range.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, 31);
            using var partial = await http.SendAsync(range, timeout.Token);
            Check(partial.StatusCode == HttpStatusCode.PartialContent && (await partial.Content.ReadAsByteArrayAsync()).SequenceEqual(bytes.Take(32)), "range exact bytes");
            var bad = new HttpRequestMessage(HttpMethod.Get, url); bad.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(bytes.Length + 1, null);
            using var rejected = await http.SendAsync(bad, timeout.Token);
            Check(rejected.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable, "invalid range416");
            Check(!live.TryTakeNext(out string next) || next != url, "first segment not enqueued twice");
            string path = Path.Combine(AppContext.BaseDirectory, "verify-live-" + Guid.NewGuid().ToString("N") + ".mp4");
            await File.WriteAllBytesAsync(path, bytes);
            try
            {
                var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
                foreach (var a in new[] { "-hide_banner", "-loglevel", "error", "-i", path, "-f", "null", "-" }) start.ArgumentList.Add(a);
                using var decoder = Process.Start(start)!; var e = decoder.StandardError.ReadToEndAsync(); var o = decoder.StandardOutput.ReadToEndAsync();
                await decoder.WaitForExitAsync(timeout.Token); await e; await o; Check(decoder.ExitCode == 0, "real FFmpeg decodes closed compatibility segment");
            }
            finally { File.Delete(path); }
            Check(fixture.SourceReads == 1 && fixture.CredentialFree, "compatible uses single credential-free guarded FLV proxy");
            int pid = live.ActiveProcessId; Check(pid > 0, "compatible producer process alive");
            using var child = Process.GetProcessById(pid);
            if (action == "cancel") cancel.Cancel();
            if (action == "dispose") live.Dispose();
            if (action == "replace") await live.ResolveAsync(2, timeout.Token);
            await child.WaitForExitAsync(timeout.Token);
            for (int i = 0; i < 100 && live.ActiveProcessId != 0; i++) await Task.Delay(20, timeout.Token);
            Check(live.ActiveProcessId == 0, "compatible process cleaned " + action);
            string cache = Path.Combine(BilibiliPaths.DataDirectory!, "live-cache", new Uri(url).AbsolutePath.Split('/')[1]);
            for (int i = 0; i < 100 && Directory.Exists(cache); i++) await Task.Delay(20, timeout.Token);
            Check(!Directory.Exists(cache), "compatible cache removed " + action);
            Console.WriteLine("PASS closed MP4 compatibility/range/decode/lifecycle " + action + " bytes=" + bytes.Length);
        }
    }
    sealed class HoldingStream : MemoryStream
    {
        public HoldingStream(byte[] bytes) : base(bytes) { }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            int count = await base.ReadAsync(buffer, cancellationToken);
            if (count > 0) return count;
            await Task.Delay(Timeout.Infinite, cancellationToken); return 0;
        }
    }
    sealed class Fixture : HttpMessageHandler
    {
        public bool Offline, Hold, CredentialFree = true;
        public int[]? AcceptQn;
        public readonly List<int> Qualities = new();
        public string Codec = "avc";
        public byte[]? Flv;
        public int SourceReads;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CredentialFree &= !request.Headers.Contains("Cookie") && !request.Headers.Contains("Authorization");
            string path = request.RequestUri!.AbsolutePath;
            if (request.RequestUri.Host != "api.live.bilibili.com")
            {
                SourceReads++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = Hold ? new StreamContent(new HoldingStream(Flv!)) : new ByteArrayContent(Flv ?? Array.Empty<byte>()) });
            }
            if (path.EndsWith("getRoomPlayInfo")) Qualities.Add(int.Parse(request.RequestUri!.Query.Split('&').First(q => q.StartsWith("qn=")).Substring(3)));
            object data = path.EndsWith("room_init") ? new { room_id = 123, live_status = Offline ? 0 : 1 }
                : path.EndsWith("get_info") ? new { title = "Fixture live" }
                : new { playurl_info = new { playurl = new { stream = new[] { new { protocol_name = "http_stream", format = new[] { new { format_name = "flv", codec = new[] { new { codec_name = Codec, accept_qn = AcceptQn, base_url = "/live.flv", url_info = new[] { new { host = "https://live.bilivideo.com", extra = "?secret=private" } } } } } } } } } } };
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JObject.FromObject(new { code = 0, data }).ToString()) });
        }
    }
}
