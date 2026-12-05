using System.Net;
using System.Net.Http.Headers;
using BilibiliScreenModule;

if (args.Contains("--cdn-live"))
{
    await RedirectChecks.RunLiveAsync(args[Array.IndexOf(args, "--cdn-live") + 1]);
    return;
}

if (args.Contains("--progressive-ffmpeg"))
{
    await ProgressiveChecks.RunAsync(args[Array.IndexOf(args, "--progressive-ffmpeg") + 1]);
    return;
}

if (args.Contains("--real-ffmpeg"))
{
    int index = Array.IndexOf(args, "--real-ffmpeg");
    await DashChecks.RunRealAsync(args[index + 1]);
    return;
}
if (args.Contains("--live-dash"))
{
    int index = Array.IndexOf(args, "--live-dash");
    string bvid = index + 1 < args.Length ? args[index + 1] : "BV1GJ411x7h7";
    if (args.Contains("--ffmpeg")) BilibiliMediaTools.FfmpegPath = Path.GetFullPath(args[Array.IndexOf(args, "--ffmpeg") + 1]);
    using var live = new BilibiliSource();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
    try
    {
        string liveLocal = await live.ResolveAsync(bvid, 1, timeout.Token, 80);
        using var liveHttp = new HttpClient(new HttpClientHandler { UseProxy = false });
        using var request = new HttpRequestMessage(HttpMethod.Get, liveLocal);
        request.Headers.Range = new RangeHeaderValue(0, 31);
        using var response = await liveHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        using var input = await response.Content.ReadAsStreamAsync(timeout.Token);
        byte[] bytes = new byte[32];
        int total = 0;
        while (total < bytes.Length)
        {
            int read = await input.ReadAsync(bytes.AsMemory(total), timeout.Token);
            if (read == 0) break;
            total += read;
        }
        bool mp4 = total == 32 && System.Text.Encoding.ASCII.GetString(bytes, 4, 4) == "ftyp";
        bool streaming = live.PlaybackMode == "DashStreaming" && response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentLength == null;
        bool completed = (live.PlaybackMode == "DashLocal" || live.IsCacheComplete) && response.StatusCode == HttpStatusCode.PartialContent;
        if ((!streaming && !completed) || !mp4) throw new InvalidOperationException("DASH live validation did not reach playable MP4: " + live.Status);
        Console.WriteLine($"PASS LIVE DASH: quality={live.ActualQuality}, mode={live.PlaybackMode}, localhost HTTP {(int)response.StatusCode}, ready after full moof/mdat; anonymous API, signed URLs omitted.");
    }
    catch (Exception ex)
    {
        Console.WriteLine("LIVE DASH unavailable: " + ex.GetType().Name + "; " + live.Status + "; details omitted.");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.Contains("--diagnose-api"))
{
    foreach (var scenario in new[] { (Proxy: false, Tls12: false), (Proxy: true, Tls12: false), (Proxy: true, Tls12: true) })
    {
        bool useProxy = scenario.Proxy;
        using var diagnostic = new HttpClient(new HttpClientHandler { UseProxy = useProxy, AllowAutoRedirect = false, UseCookies = false, SslProtocols = scenario.Tls12 ? System.Security.Authentication.SslProtocols.Tls12 : System.Security.Authentication.SslProtocols.None }) { Timeout = TimeSpan.FromSeconds(15) };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "https://api.bilibili.com/x/web-interface/view?bvid=BV1GJ411x7h7");
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 BilibiliScreenModule/1.0");
            request.Headers.Referrer = new Uri("https://www.bilibili.com/");
            using var response = await diagnostic.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            Console.WriteLine($"API diagnostic UseProxy={useProxy}, TLS12={scenario.Tls12}: HTTP {(int)response.StatusCode}");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"API diagnostic UseProxy={useProxy}, TLS12={scenario.Tls12}: fixed unsigned API endpoint failure");
            for (Exception? current = ex; current != null; current = current.InnerException)
                Console.WriteLine(current.GetType().Name + ": " + current.Message);
        }
    }
    return;
}

if (args.Contains("--live"))
{
    int option = Array.IndexOf(args, "--live");
    string bvid = option + 1 < args.Length ? args[option + 1] : "BV1GJ411x7h7";
    using var live = new BilibiliSource();
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
    string url = await live.ResolveAsync(bvid, 1, timeout.Token);
    using var transport = new HttpClient(new HttpClientHandler { UseProxy = false });
    using var request = new HttpRequestMessage(HttpMethod.Get, url);
    request.Headers.Range = new RangeHeaderValue(0, 31);
    request.Headers.TryAddWithoutValidation("GetContentFeatures.DLNA.ORG", "1");
    using var response = await transport.SendAsync(request, timeout.Token);
    byte[] bytes = await response.Content.ReadAsByteArrayAsync(timeout.Token);
    bool ftyp = bytes.Length >= 8 && System.Text.Encoding.ASCII.GetString(bytes, 4, 4) == "ftyp";
    if (response.StatusCode != HttpStatusCode.PartialContent || bytes.Length != 32 || !ftyp)
        throw new Exception($"Live MP4 probe failed: HTTP {(int)response.StatusCode}, bytes={bytes.Length}, ftyp={ftyp}.");
    Console.WriteLine($"PASS LIVE: HTTP {(int)response.StatusCode}, bytes={bytes.Length}, MP4 ftyp={ftyp}; signed URL omitted.");
    return;
}

int checks = 0;
void Check(bool value, string label) { if (!value) throw new Exception(label); checks++; }
{
    var view = Newtonsoft.Json.Linq.JObject.Parse("{\"duration\":300,\"pages\":[{\"duration\":120,\"part\":\"第一P\"},{\"duration\":180,\"part\":\"第二P\"}]}");
    Check(BilibiliSource.ReadDuration(view["pages"]![1]) == 180, "duration belongs to selected page");
    Check(BilibiliSource.ReadDuration(null, view) == 300, "single-page total duration fallback");
    Check(BilibiliSource.ReadDuration(Newtonsoft.Json.Linq.JObject.Parse("{\"duration\":-1}")) == 0, "invalid duration stays unknown");
    Check(BilibiliSource.ReadDuration(Newtonsoft.Json.Linq.JObject.Parse("{\"duration\":\"unknown\"}")) == 0, "nonnumeric duration stays unknown");
    Check(BilibiliSource.ReadDuration(new Newtonsoft.Json.Linq.JObject { ["duration"] = double.NaN }) == 0, "nonfinite duration stays unknown");
    var parts = BilibiliSource.ReadPlaylist(view, "BV1GJ411x7h7");
    Check(parts.Count == 2 && parts[1].Page == 2 && parts[1].Title == "第二P", "multi-P queue preserves order and page numbers");
    view["ugc_season"] = Newtonsoft.Json.Linq.JObject.Parse("{\"sections\":[{\"episodes\":[{\"bvid\":\"BV1GJ411x7h7\",\"title\":\"当前集\"},{\"bvid\":\"bad\"}]},{\"episodes\":[{\"bvid\":\"BV1GJ411x7h7\"},{\"bvid\":\"BV1234567890\",\"title\":\"下一集\"}]}]}");
    var season = BilibiliSource.ReadPlaylist(view, "BV1GJ411x7h7");
    Check(season.Count == 2 && season[1].Bvid == "BV1234567890" && season[1].Page == 1, "season sections preserve order and remove bad IDs and duplicates");
    Check(BilibiliSource.ReadPlaylist(view, "BVaaaaaaaaaa")[1].Page == 2, "unrelated season falls back to selected video's pages");
    view["ugc_season"] = Newtonsoft.Json.Linq.JObject.Parse("{\"sections\":[null,{\"episodes\":\"bad\"}]}");
    Check(BilibiliSource.ReadPlaylist(view, "BV1GJ411x7h7").Count == 2, "malformed optional season cannot block multi-P playback");
    view["pages"] = new Newtonsoft.Json.Linq.JArray(Enumerable.Range(0, 250).Select(i => new Newtonsoft.Json.Linq.JObject { ["part"] = "P" + i }));
    Check(BilibiliSource.ReadPlaylist(view, "BV1GJ411x7h7").Count == 200, "queue has a bounded size");
}
async Task Reject(Func<Task> action, string contains)
{
    try { await action(); throw new Exception("Expected rejection: " + contains); }
    catch (InvalidOperationException ex) { Check(ex.Message.Contains(contains), "clear error: " + contains); Check(!ex.ToString().Contains("secret-signature"), "no signature in error"); }
}
foreach (string url in new[] { "http://cdn.bilivideo.com/v.mp4", "https://bilivideo.com.evil.test/v.mp4", "https://evilbilivideo.com/v.mp4", "https://127.0.0.1/v.mp4", "https://u:p@cdn.bilivideo.com/v.mp4", "https://cdn.bilivideo.com:444/v.mp4", "https://cdn.bilivideo.com/v.mp4#frag" })
    Check(!BilibiliSource.IsAllowedCdn(new Uri(url)), "reject untrusted CDN");
Check(BilibiliSource.IsAllowedCdn(new Uri("https://a.bilivideo.com/v.mp4?sign=secret-signature")), "allow HTTPS CDN");
foreach (string range in new[] { "bytes=0-", "bytes=0-0", "bytes=3-6", "bytes=-1", "bytes=9223372036854775807-" })
    Check(BilibiliSource.ValidRange(range), "accept valid single range");
foreach (string range in new[] { "bytes=-", "bytes=-0", "bytes=5-2", "bytes=1-2,3-4", "bytes=9223372036854775808-", "bytes=+1-2", "items=0-1", "bytes=0- 1" })
    Check(!BilibiliSource.ValidRange(range), "reject invalid/multiple/overflow range");
var handler = new FakeHandler();
bool metadataOnly = args.Contains("--metadata-only");
using var source = new BilibiliSource(handler, !metadataOnly);
using var http = new HttpClient(new HttpClientHandler { UseProxy = false });
string local = await source.ResolveAsync("BV1xx411c7mD", 1, default);
Check(new Uri(local).IsLoopback && !local.Contains("secret"), "local-only URL");
Check(handler.PlayQuery.Contains("fnval=1") && handler.PlayQuery.Contains("cid=42"), "progressive fallback and selected CID");
Check(handler.SawDashQuery, "DASH preferred query uses fnval=16 and AVC preference");
checks += await DashChecks.RunAsync(metadataOnly);
checks += await RedirectChecks.RunAsync();
if (metadataOnly)
{
    foreach (var test in new[] { ("segments", "Multi-segment"), ("dash", "progressive MP4"), ("host", "untrusted"), ("codec", "codec") })
    {
        handler.Mode = test.Item1;
        await Reject(() => source.ResolveAsync("BV1xx411c7mD", 1, default), test.Item2);
    }
    handler.Mode = "ok";
    await Reject(() => source.ResolveAsync("BV1xx411c7mD", 2, default), "page does not exist");
    using var cancellation = new CancellationTokenSource();
    cancellation.Cancel();
    try { await source.ResolveAsync("BV1xx411c7mD", 1, cancellation.Token); throw new Exception("missing cancellation"); }
    catch (OperationCanceledException) { checks++; }
    Check(await source.ResolveAsync("BV1xx411c7mD", 1, default) == local, "refresh preserves route");
    source.Dispose();
    try { await source.ResolveAsync("BV1xx411c7mD", 1, default); throw new Exception("disposed resolve accepted"); }
    catch (ObjectDisposedException) { checks++; }
    Console.WriteLine($"PASS: {checks} metadata/security checks; loopback integration was explicitly skipped.");
    return;
}
using (var request = new HttpRequestMessage(HttpMethod.Get, local))
{
    request.Headers.Range = new RangeHeaderValue(3, 6);
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.PartialContent, "206");
    Check(await response.Content.ReadAsStringAsync() == "3456", "range body");
    Check(response.Content.Headers.ContentRange?.ToString() == "bytes 3-6/10", "content range");
    Check(handler.LastRange == "bytes=3-6" && handler.SawHeaders, "range and required CDN headers");
}
using (var request = new HttpRequestMessage(HttpMethod.Head, local))
using (var response = await http.SendAsync(request))
{
    Check(response.Content.Headers.ContentLength == 10, "HEAD length");
    Check((await response.Content.ReadAsByteArrayAsync()).Length == 0, "HEAD no body");
    Check(handler.LastMethod == HttpMethod.Head, "HEAD forwarded");
}
int calls = handler.MediaCalls;
using (var response = await http.GetAsync(local + "?target=https://evil.test")) Check(response.StatusCode == HttpStatusCode.NotFound, "reject query injection");
using (var request = new HttpRequestMessage(HttpMethod.Post, local))
using (var response = await http.SendAsync(request)) Check(response.StatusCode == HttpStatusCode.MethodNotAllowed, "GET HEAD only");
using (var request = new HttpRequestMessage(HttpMethod.Get, local))
{
    request.Headers.TryAddWithoutValidation("Range", "bytes=1-2,4-5");
    using var response = await http.SendAsync(request);
    Check(response.StatusCode == HttpStatusCode.BadRequest, "reject multiple ranges");
}
Check(handler.MediaCalls == calls, "invalid requests never reach upstream");
handler.Mode = "segments";
await Reject(() => source.ResolveAsync("BV1xx411c7mD", 1, default), "Multi-segment");
handler.Mode = "dash";
await Reject(() => source.ResolveAsync("BV1xx411c7mD", 1, default), "progressive MP4");
handler.Mode = "host";
await Reject(() => source.ResolveAsync("BV1xx411c7mD", 1, default), "untrusted");
handler.Mode = "codec";
await Reject(() => source.ResolveAsync("BV1xx411c7mD", 1, default), "codec");
handler.Mode = "ok";
await Reject(() => source.ResolveAsync("BV1xx411c7mD", 2, default), "page does not exist");
using (var cancelled = new CancellationTokenSource())
{
    cancelled.Cancel();
    try { await source.ResolveAsync("BV1xx411c7mD", 1, cancelled.Token); throw new Exception("missing cancellation"); }
    catch (OperationCanceledException) { checks++; }
}
handler.Mode = "redirect";
using (var response = await http.GetAsync(local)) Check(response.StatusCode == HttpStatusCode.BadGateway, "reject external redirect");
Check(!handler.SawUntrustedRequest, "never request external redirect");
handler.Mode = "expired";
using (var response = await http.GetAsync(local)) Check(response.StatusCode == HttpStatusCode.BadGateway, "expired stream signals retry");
handler.Mode = "backup";
Check(await source.ResolveAsync("BV1xx411c7mD", 1, default) == local, "trusted backup recovers untrusted primary");
handler.Mode = "ok";
Check(await source.ResolveAsync("BV1xx411c7mD", 1, default) == local, "re-resolve preserves secret loopback route");
using (var response = await http.GetAsync(local)) Check(await response.Content.ReadAsStringAsync() == "0123456789", "recovery after refresh");
async Task<string> RawRequest(string text)
{
    var uri = new Uri(local);
    using var tcp = new System.Net.Sockets.TcpClient();
    await tcp.ConnectAsync(IPAddress.Loopback, uri.Port);
    using var network = tcp.GetStream();
    await network.WriteAsync(System.Text.Encoding.ASCII.GetBytes(text));
    using var reader = new StreamReader(network);
    return await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(5));
}
var localUri = new Uri(local);
string prefix = "GET " + localUri.PathAndQuery + " HTTP/1.1\r\nHost: " + localUri.Authority + "\r\n";
Check((await RawRequest(prefix + "GetContentFeatures.DLNA.ORG: 1\r\nRange: bytes=3-6\r\n\r\n")).StartsWith("HTTP/1.1 206"), "Windows Media Foundation DLNA probe is accepted");
Check((await RawRequest(prefix + "X!#$%&'*+-.^_`|~: token\r\n\r\n")).StartsWith("HTTP/1.1 200"), "all RFC tchar header-name characters are accepted");
Check((await RawRequest(prefix + "Bad(Header: value\r\n\r\n")).StartsWith("HTTP/1.1 400"), "invalid header-name characters remain rejected");
Check((await RawRequest(prefix + "Host: attacker\r\n\r\n")).StartsWith("HTTP/1.1 400"), "reject duplicate headers");
Check((await RawRequest(prefix + "Transfer-Encoding: chunked\r\n\r\n")).StartsWith("HTTP/1.1 400"), "reject request bodies and transfer encoding");
try { Check((await RawRequest(prefix + "X-Padding: " + new string('a', 17000) + "\r\n\r\n")).StartsWith("HTTP/1.1 400"), "16KiB header cap"); }
catch (IOException) { checks++; } // Closing with unread over-limit bytes may reset TCP on Windows.
Check((await RawRequest("GET " + localUri.PathAndQuery + " HTTP/1.1\r\nHost: attacker\r\n\r\n")).StartsWith("HTTP/1.1 404"), "reject unexpected Host");
using (var slow = new System.Net.Sockets.TcpClient())
{
    await slow.ConnectAsync(IPAddress.Loopback, localUri.Port);
    using var network = slow.GetStream();
    await network.WriteAsync(System.Text.Encoding.ASCII.GetBytes(prefix));
    using var reader = new StreamReader(network);
    Check((await reader.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(12))).StartsWith("HTTP/1.1 400"), "10-second header deadline");
}
using (var limitSource = new BilibiliSource(new FakeHandler { Mode = "stream" }))
{
    string limitUrl = await limitSource.ResolveAsync("BV1xx411c7mD", 1, default);
    var responses = new List<HttpResponseMessage>();
    try
    {
        for (int i = 0; i < 4; i++) responses.Add(await http.GetAsync(limitUrl, HttpCompletionOption.ResponseHeadersRead));
        using var extra = new System.Net.Sockets.TcpClient();
        await extra.ConnectAsync(IPAddress.Loopback, new Uri(limitUrl).Port);
        byte[] eof = new byte[1];
        Check(await extra.GetStream().ReadAsync(eof).AsTask().WaitAsync(TimeSpan.FromSeconds(2)) == 0, "fifth connection rejected");
    }
    finally { foreach (var response in responses) response.Dispose(); }
}
// An effectively unlimited stream proves headers are returned and chunks are forwarded without buffering the movie.
handler.Mode = "stream";
using (var response = await http.GetAsync(local, HttpCompletionOption.ResponseHeadersRead))
{
    using var input = await response.Content.ReadAsStreamAsync();
    byte[] small = new byte[128];
    Check(await input.ReadAsync(small) > 0, "stream forwards before upstream EOF");
    Check(handler.StreamBytes < 4 * 1024 * 1024, "bounded prefetch");
    source.Dispose();
    await handler.StreamStopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
    checks++;
}
try { await source.ResolveAsync("BV1xx411c7mD", 1, default); throw new Exception("disposed resolve accepted"); }
catch (ObjectDisposedException) { checks++; }
Console.WriteLine($"PASS: {checks} BilibiliSource checks (offline APIs + real loopback HTTP; no signed URLs logged).");

sealed class FakeHandler : HttpMessageHandler
{
    public string Mode = "ok", PlayQuery = "", LastRange = "";
    public HttpMethod? LastMethod;
    public bool SawHeaders, SawUntrustedRequest, SawDashQuery;
    public int MediaCalls, StreamBytes;
    public TaskCompletionSource<bool> StreamStopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        if (request.RequestUri!.Host == "api.bilibili.com")
        {
            if (request.RequestUri.AbsolutePath.EndsWith("view")) return Json("{\"code\":0,\"data\":{\"pages\":[{\"cid\":42}]}}");
            PlayQuery = request.RequestUri.Query;
            SawDashQuery |= PlayQuery.Contains("fnval=16") && PlayQuery.Contains("prefer_codec_type=7");
            string format = Mode == "dash" ? "dash" : "mp4";
            string address = (Mode == "host" || Mode == "backup") ? "https://evil.test/secret-signature" : "https://a.bilivideo.com/v.mp4?sign=secret-signature";
            string part = "{\"url\":\"" + address + "\"" + (Mode == "backup" ? ",\"backup_url\":[\"https://evil.test/no\",\"https://a.bilivideo.com/v.mp4?sign=secret-signature\"]" : "") + "}";
            return Json("{\"code\":0,\"data\":{\"format\":\"" + format + "\",\"video_codecid\":" + (Mode == "codec" ? "12" : "7") + ",\"durl\":[" + part + (Mode == "segments" ? "," + part : "") + "]}}");
        }
        SawUntrustedRequest |= !BilibiliSource.IsAllowedCdn(request.RequestUri);
        Interlocked.Increment(ref MediaCalls);
        LastMethod = request.Method;
        LastRange = request.Headers.Range?.ToString() ?? "";
        SawHeaders = request.Headers.Referrer?.Host == "www.bilibili.com" && request.Headers.UserAgent.Count > 0;
        if (Mode == "redirect") { var redirect = new HttpResponseMessage(HttpStatusCode.Redirect); redirect.Headers.Location = new Uri("https://evil.test/secret-signature"); return Task.FromResult(redirect); }
        if (Mode == "expired") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Forbidden));
        if (Mode == "stream") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InfiniteStream(this)) });
        var response = new HttpResponseMessage(LastRange.Length > 0 ? HttpStatusCode.PartialContent : HttpStatusCode.OK)
        { Content = new StringContent(LastRange.Length > 0 ? "3456" : "0123456789") };
        if (LastRange.Length > 0) response.Content.Headers.ContentRange = new ContentRangeHeaderValue(3, 6, 10);
        return Task.FromResult(response);
    }
    private static Task<HttpResponseMessage> Json(string json) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
    sealed class InfiniteStream : Stream
    {
        readonly FakeHandler owner;
        public InfiniteStream(FakeHandler owner) { this.owner = owner; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            await Task.Delay(10, token);
            buffer.Span.Fill(42);
            Interlocked.Add(ref owner.StreamBytes, buffer.Length);
            return buffer.Length;
        }
        protected override void Dispose(bool disposing) { owner.StreamStopped.TrySetResult(true); base.Dispose(disposing); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
