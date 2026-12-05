using System.Net;
using BilibiliScreenModule;
using Newtonsoft.Json.Linq;

internal static class RedirectChecks
{
    internal static async Task<int> RunAsync()
    {
        int count = 0;
        foreach (string mode in new[] { "success", "second", "blocked", "status304", "range416", "cancel", "non-upos", "wrong-path" })
        {
            var handler = new RedirectHandler(mode);
            using var source = new BilibiliSource(handler, false);
            source.SetSession("private-session");
            string host = mode == "non-upos" ? "a.bilivideo.com" : "upos-sz-mirrorhw.bilivideo.com";
            string path = mode == "wrong-path" ? "/other/video.mp4" : "/upgcxcode/00/01/movie.mp4";
            try
            {
                using var response = await source.SendMediaAsync(new Uri("https://" + host + path + "?sign=private-signature%2F%2B+&key=1&key=2&empty="), HttpMethod.Get, "bytes=0-31", null, default);
                var expected = mode == "status304" ? HttpStatusCode.NotModified : mode == "range416" ? HttpStatusCode.RequestedRangeNotSatisfiable : HttpStatusCode.PartialContent;
                if (mode is "blocked" or "non-upos" or "wrong-path" or "cancel" || response.StatusCode != expected) throw new Exception("unexpected redirect result " + mode);
            }
            catch (InvalidOperationException error) when (mode is "blocked" or "non-upos" or "wrong-path")
            {
                string summary = BilibiliSource.FailureSummary(error);
                if (!summary.Contains("重定向") || summary.Contains("signature")) throw new Exception("unsafe or unclear redirect failure");
            }
            catch (OperationCanceledException) when (mode == "cancel") { }
            if (handler.Unsafe || handler.MirrorCalls != (mode == "second" || mode == "blocked" ? 2 : mode is "status304" or "non-upos" or "wrong-path" or "cancel" ? 0 : 1)) throw new Exception("redirect safety/count " + mode);
            count++;
        }
        return count;
    }

    internal static async Task RunLiveAsync(string bvid)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(90));
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 BilibiliScreenModule/1.0");
        http.DefaultRequestHeaders.Referrer = new Uri("https://www.bilibili.com/");
        var view = JObject.Parse(await http.GetStringAsync("https://api.bilibili.com/x/web-interface/view?bvid=" + bvid, timeout.Token));
        long cid = view["data"]!["pages"]![0]!["cid"]!.Value<long>();
        var play = JObject.Parse(await http.GetStringAsync("https://api.bilibili.com/x/player/playurl?bvid=" + bvid + "&cid=" + cid + "&qn=32&fnval=1&fnver=0&fourk=0", timeout.Token));
        var part = play["data"]!["durl"]![0]!;
        var addresses = new List<string> { part["url"]!.Value<string>()! };
        if (part["backup_url"] is JArray backups) addresses.AddRange(backups.Values<string>().OfType<string>());
        using var source = new BilibiliSource();
        int passed = 0;
        foreach (string address in addresses)
        {
            var uri = new Uri(address);
            if (!BilibiliSource.IsAllowedCdn(uri)) continue;
            using var response = await source.SendMediaAsync(uri, HttpMethod.Get, "bytes=0-31", null, timeout.Token);
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            byte[] prefix = new byte[12];
            int read = 0;
            while (read < prefix.Length)
            {
                int n = await stream.ReadAsync(prefix.AsMemory(read), timeout.Token);
                if (n == 0) break;
                read += n;
            }
            if (response.StatusCode != HttpStatusCode.PartialContent || read != 12 || System.Text.Encoding.ASCII.GetString(prefix, 4, 4) != "ftyp") throw new Exception("Live CDN probe did not return a valid MP4 prefix");
            passed++;
        }
        if (passed == 0) throw new Exception("No trusted candidates tested");
        var fullUri = addresses.Select(address => new Uri(address)).First(BilibiliSource.IsAllowedCdn);
        using var full = await source.SendMediaAsync(fullUri, HttpMethod.Get, null, null, timeout.Token);
        using var body = await full.Content.ReadAsStreamAsync(timeout.Token);
        byte[] buffer = new byte[64 * 1024];
        long total = 0;
        int bytes;
        while ((bytes = await body.ReadAsync(buffer, timeout.Token)) != 0)
        {
            total += bytes;
            if (total > 64 * 1024 * 1024) throw new Exception("Diagnostic download cap exceeded");
        }
        if (full.StatusCode != HttpStatusCode.OK || total <= 0 || total != full.Content.Headers.ContentLength) throw new Exception("Full CDN GET incomplete");
        Console.WriteLine("PASS live affected video: " + passed + " trusted CDN candidates returned HTTP206 and MP4 prefix; full GET HTTP200, " + total + " bytes through production transport (no signed URLs logged).");
    }

    private sealed class RedirectHandler : HttpMessageHandler
    {
        private readonly string mode;
        internal RedirectHandler(string mode) { this.mode = mode; }
        internal int MirrorCalls;
        internal bool Unsafe;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var uri = request.RequestUri!;
            Unsafe |= !BilibiliSource.IsAllowedCdn(uri) || request.Headers.Contains("Cookie") || request.Headers.Contains("Authorization")
                || request.Headers.Range?.ToString() != "bytes=0-31" || uri.Query != "?sign=private-signature%2F%2B+&key=1&key=2&empty=";
            bool mirror = uri.Host is "upos-sz-mirrorcos.bilivideo.com" or "upos-sz-mirrorali.bilivideo.com";
            if (mirror) MirrorCalls++;
            if (mode == "cancel") throw new OperationCanceledException(new CancellationToken(true));
            if (mode == "status304") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotModified));
            if (mirror && mode != "blocked")
            {
                var status = mode == "second" && MirrorCalls == 1 ? HttpStatusCode.Forbidden : mode == "range416" ? HttpStatusCode.RequestedRangeNotSatisfiable : HttpStatusCode.PartialContent;
                return Task.FromResult(new HttpResponseMessage(status) { Content = new ByteArrayContent(new byte[32]) });
            }
            var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
            redirect.Headers.Location = new Uri("https://outside.test/private-signature");
            return Task.FromResult(redirect);
        }
    }
}
