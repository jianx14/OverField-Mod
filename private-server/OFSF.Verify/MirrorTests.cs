using System.Net;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

internal static class MirrorTests
{
    public static async Task RunAsync()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "ofsf-mirror-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "fixture.json");
        var selected = OFSFNodeSelector.DefaultLinks[0];
        int requests = 0;
        using var client = new OFSFClient(selected, path, null, () => new Handler(request =>
        {
            if (request.RequestUri!.Host != "103.45.137.51" || request.Headers.Host != "103.45.137.51:41578" || request.RequestUri.Fragment.Length != 0)
                throw new Exception("Pinned request host or fragment forwarding regression");
            requests++;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(new {
                realm = "overfield-local-v1", slot = "ofp_" + new string('a', 32), ticket = "oft_" + new string('b',43)
            }), Encoding.UTF8, "application/json") };
        }));
        try
        {
            foreach (string link in OFSFNodeSelector.DefaultLinks)
                if (!client.IsAccountBound(link)) throw new Exception("Explicit mirror trust group rejected");
            if (client.IsAccountBound("https://unknown.invalid") || client.IsAccountBound(selected.Replace("103.45.137.51", "unknown.invalid")) || client.IsAccountBound(selected.Replace("7ffe", "0ffe")))
                throw new Exception("Unrelated account binding accepted");
            using var unrelated = new OFSFClient("https://fixture.invalid#ofsf=" + new string('0',64), path);
            if (unrelated.IsAccountBound("https://home-www.u3980474.nyat.app:18443")) throw new Exception("Legacy binding adopted by unrelated pin");
            foreach (var binding in new[] { "https://home-www.u3980474.nyat.app:18443", OFSFNodeSelector.DefaultLinks[1] })
            {
                string json = JsonSerializer.Serialize(new { endpoint = binding, username = "fixture-user", password = "fixture-password" });
                await File.WriteAllTextAsync(path, json);
                await client.LoginAsync();
                if (await File.ReadAllTextAsync(path) != json) throw new Exception("Existing account was rewritten during mirror login");
            }
            if (requests != 4) throw new Exception("Unexpected account retries or routing");
            Console.WriteLine("PASS explicit mirror binding, legacy migration scope, pinned Host routing, fragment isolation and unchanged account storage");
        }
        finally { File.Delete(path); Directory.Delete(directory); }
    }
    private sealed class Handler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage,HttpResponseMessage> send;
        public Handler(Func<HttpRequestMessage,HttpResponseMessage> send) => this.send = send;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => Task.FromResult(send(request));
    }
}
