using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using OverField.PrivateServer;

const string Pin = "7ffe4631eefc89a9252f1173d1b7e6b36ae0994da5c9eb9d18a64ca198a3ec36";
string Link(int port, string? pin = Pin) => "https://127.0.0.1:" + port + (pin == null ? "" : "#ofsf=" + pin);
void Check(bool condition, string message) { if (!condition) throw new Exception(message); }
async Task Throws<T>(Func<Task> action) where T : Exception
{
    try { await action(); }
    catch (T) { return; }
    throw new Exception("Expected " + typeof(T).Name);
}
var passed = 0;
async Task Test(string name, Func<Task> action) { await action(); passed++; Console.WriteLine("PASS " + name); }
Task<OFSFEndpoint> Select(IReadOnlyList<string> links, Func<OFSFEndpoint, CancellationToken, Task<TimeSpan>> probe,
    CancellationToken ct = default, Action<string>? log = null, double budgetMs = 1000)
    => OFSFNodeSelector.SelectAsync(links, log, ct, probe, TimeSpan.FromMilliseconds(budgetMs));

await Test("defaults are four pinned r30 nodes", () =>
{
    Check(OFSFNodeSelector.DefaultLinks.Count == 4, "count");
    Check(OFSFNodeSelector.DefaultLinks.All(s => OFSFEndpoint.Parse(s).Pin == Pin), "pin");
    return Task.CompletedTask;
});
await Test("waits for all nodes, selects lowest median, suppresses outlier", async () =>
{
    var calls = new System.Collections.Concurrent.ConcurrentDictionary<int, int>();
    var logs = new List<string>();
    var watch = Stopwatch.StartNew();
    var selected = await Select(new[] { Link(1001), Link(1002), Link(1003) }, async (ep, ct) =>
    {
        var n = calls.AddOrUpdate(ep.Origin.Port, 1, (_, old) => old + 1);
        await Task.Delay(ep.Origin.Port == 1003 ? 30 : 2, ct);
        return TimeSpan.FromMilliseconds(ep.Origin.Port == 1001 ? (n == 1 ? 1 : 80) : ep.Origin.Port == 1002 ? 20 : 100);
    }, log: line => { lock (logs) logs.Add(line); });
    Check(selected.Origin.Port == 1002, "must choose median, not first sample or first completed");
    Check(calls.Values.All(n => n == 3) && watch.ElapsedMilliseconds >= 70, "all samples awaited");
    Check(logs.Count == 3 && logs.All(s => !s.Contains(Pin) && !s.Contains('#')), "safe origin/latency diagnostics");
});
await Test("failed node excluded", async () =>
{
    var result = await Select(new[] { Link(1001), Link(1002) }, (ep, _) => ep.Origin.Port == 1001
        ? Task.FromException<TimeSpan>(new SocketException()) : Task.FromResult(TimeSpan.FromMilliseconds(9)));
    Check(result.Origin.Port == 1002, "failure chosen");
});
await Test("certificate failure excludes even node with earlier success", async () =>
{
    int calls = 0;
    var result = await Select(new[] { Link(1001), Link(1002) }, (ep, _) => ep.Origin.Port == 1001 && ++calls == 2
        ? Task.FromException<TimeSpan>(new AuthenticationException("secret pin ticket"))
        : Task.FromResult(TimeSpan.FromMilliseconds(ep.Origin.Port == 1001 ? 1 : 50)));
    Check(result.Origin.Port == 1002, "partially verified node chosen");
});
await Test("all failures use sanitized error", async () =>
{
    try { await Select(new[] { Link(1001) }, (_, _) => Task.FromException<TimeSpan>(new IOException("secret"))); }
    catch (IOException ex) { Check(!ex.ToString().Contains("secret"), "unsafe exception"); return; }
    throw new Exception("expected failure");
});
await Test("cancellation propagates", async () =>
{
    using var cts = new CancellationTokenSource(30);
    await Throws<OperationCanceledException>(() => Select(new[] { Link(1001), Link(1002) }, async (_, ct) =>
    { await Task.Delay(5000, ct); return TimeSpan.Zero; }, cts.Token));
    using var already = new CancellationTokenSource(); already.Cancel();
    await Throws<OperationCanceledException>(() => Select(new[] { Link(1001) }, (_, _) => throw new Exception(), already.Token));
});
await Test("node deadlines run concurrently and remain bounded", async () =>
{
    var watch = Stopwatch.StartNew();
    await Throws<IOException>(() => Select(new[] { Link(1001), Link(1002), Link(1003) }, async (_, ct) =>
    { await Task.Delay(5000, ct); return TimeSpan.Zero; }, budgetMs: 80));
    Check(watch.Elapsed < TimeSpan.FromSeconds(1), "serial or unbounded timeout");
});
await Test("mixed/missing pins and excessive nodes rejected before probing", async () =>
{
    int calls = 0;
    Task<TimeSpan> Probe(OFSFEndpoint _, CancellationToken ct) { calls++; return Task.FromResult(TimeSpan.Zero); }
    await Throws<ArgumentException>(() => Select(new[] { Link(1001), Link(1002, new string('a', 64)) }, Probe));
    await Throws<ArgumentException>(() => Select(new[] { Link(1001, null) }, Probe));
    await Throws<ArgumentException>(() => Select(Array.Empty<string>(), Probe));
    await Throws<ArgumentException>(() => Select(Enumerable.Repeat(Link(1001), 9).ToArray(), Probe));
    Check(calls == 0, "realm validated after connect");
});
await Test("logging errors do not disrupt selection", async () =>
{
    await Select(new[] { Link(1001) }, (_, _) => Task.FromResult(TimeSpan.Zero), log: _ => throw new Exception());
});

// Real X509 certificates exercise the production validation callback without key-store writes.
using var rsa = RSA.Create(2048);
var request = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
var san = new SubjectAlternativeNameBuilder();
san.AddIpAddress(IPAddress.Loopback);
request.CertificateExtensions.Add(san.Build());
using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
string localPin = Convert.ToHexString(SHA256.HashData(certificate.RawData)).ToLowerInvariant();
await Test("real self-signed DER pin, hostname, validity and missing certificate", () =>
{
    var endpoint = OFSFEndpoint.Parse(Link(1001, localPin));
    Check(endpoint.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateChainErrors), "exact DER rejected");
    Check(!OFSFEndpoint.Parse(Link(1001)).ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateChainErrors), "wrong DER accepted");
    Check(!endpoint.ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateNameMismatch), "name mismatch accepted");
    Check(!endpoint.ValidateCertificate(null, SslPolicyErrors.RemoteCertificateNotAvailable), "missing cert accepted");
    Check(!endpoint.ValidateCertificateAt(certificate, SslPolicyErrors.RemoteCertificateChainErrors, DateTimeOffset.UtcNow.AddDays(3)), "expired accepted");
    Check(!OFSFEndpoint.Parse(Link(1001, null)).ValidateCertificate(certificate, SslPolicyErrors.RemoteCertificateChainErrors), "unpinned self signed accepted");
    return Task.CompletedTask;
});
await Test("region group normalized and malformed regions rejected", async () =>
{
    string Group(string json) { using var doc = System.Text.Json.JsonDocument.Parse(json); return OFSFNodeSelector.ParseRegionGroup(doc.RootElement); }
    const string id = "0123456789abcdef0123456789abcdef";
    Check(Group("{\"realm\":\"overfield-local-v1\",\"realm_id\":\"" + id + "\",\"public_endpoints\":[\"https://a:12\",\"https://b:13\"]}") ==
        Group("{\"realm\":\"overfield-local-v1\",\"realm_id\":\"" + id + "\",\"public_endpoints\":[\"https://b:13\",\"https://a:12\"]}"), "order changes group");
    Check(Group("{\"realm\":\"overfield-local-v1\",\"public_ports\":[12,13]}") !=
        Group("{\"realm\":\"overfield-local-v1\",\"public_ports\":[12,14]}"), "ports ignored");
    foreach (string json in new[] { "{}", "{\"realm\":\"evil\",\"public_ports\":[1]}",
        "{\"realm\":\"overfield-local-v1\",\"public_ports\":[\"1\"]}",
        "{\"realm\":\"overfield-local-v1\",\"public_endpoints\":[\"https://a\"]}",
        "{\"realm\":\"overfield-local-v1\",\"public_ports\":[]}" })
        await Throws<IOException>(() => { Group(json); return Task.CompletedTask; });
});
await Test("explicit mirror fallback, published group exclusion and conflict", async () =>
{
    async Task<OFSFEndpoint> Verified(Func<OFSFEndpoint, string> group, List<string>? logs = null)
        => await OFSFNodeSelector.SelectVerifiedAsync(new[] { Link(1001), Link(1002) },
            s => { lock (logs ?? new List<string>()) logs?.Add(s); }, default,
            (e, _) => Task.FromResult(group(e)), (e, _) => Task.FromResult(TimeSpan.FromMilliseconds(e.Origin.Port - 1000)), TimeSpan.FromSeconds(1));
    var logs = new List<string>();
    Check((await Verified(_ => "", logs)).Origin.Port == 1001, "explicit group fallback failed");
    Check(logs.Any(s => s.Contains("explicitly configured")) && logs.Last().StartsWith("Selected "), "fallback/selection diagnostic missing");
    Check((await Verified(e => e.Origin.Port == 1001 ? "" : "id|group")).Origin.Port == 1002, "missing metadata node selected");
    await Throws<IOException>(() => Verified(e => e.Origin.Port.ToString()));
});
await Test("region IO diagnostics preserve chain and privacy without TLS or replay", async () =>
{
    var logs = new List<string>(); int regionCalls = 0, tlsCalls = 0;
    const string secret = "credential=hidden ticket=hidden C:\\Users\\private\\account.json #ofsf=";
    var failure = new IOException(secret + Pin, new HttpRequestException(secret, new SocketException((int)SocketError.ConnectionReset)));
    failure.Data["secret"] = secret;
    await Throws<IOException>(() => OFSFNodeSelector.SelectVerifiedAsync(new[] { Link(1001) }, logs.Add, default,
        (_, _) => { regionCalls++; return Task.FromException<string>(failure); },
        (_, _) => { tlsCalls++; return Task.FromResult(TimeSpan.Zero); }, TimeSpan.FromSeconds(1)));
    Check(regionCalls == 1 && tlsCalls == 0, "failure caused retry or TLS sample");
    Check(logs.Contains("https://127.0.0.1:1001 unavailable: connection or protocol"), "legacy failure changed");
    var detail = logs.Single(s => s.StartsWith("[NodeProbe]"));
    Check(detail.Contains("stage=regionProbe error=IOException hresult=80131620") &&
        detail.Contains("error=HttpRequestException hresult=" + failure.InnerException!.HResult.ToString("X8", System.Globalization.CultureInfo.InvariantCulture)) &&
        detail.Contains("error=SocketException") && detail.Contains("socket=ConnectionReset"), "chain/stage metadata missing");
    Check(!string.Join("\n", logs).Contains("hidden") && !detail.Contains("Users") && !detail.Contains("account.json") &&
        !detail.Contains(Pin) && !detail.Contains('#') && !detail.Contains("secret"), "secret diagnostic leakage");
});
await Test("TLS sample diagnostics retain phase and successful-region cache", async () =>
{
    var logs = new List<string>(); int regionCalls = 0, tlsCalls = 0;
    await Throws<IOException>(() => OFSFNodeSelector.SelectVerifiedAsync(new[] { Link(1001) }, logs.Add, default,
        (_, _) => { regionCalls++; return Task.FromResult(""); },
        (_, _) => ++tlsCalls == 2 ? Task.FromException<TimeSpan>(new AuthenticationException("do-not-log")) : Task.FromResult(TimeSpan.Zero),
        TimeSpan.FromSeconds(1)));
    Check(regionCalls == 1 && tlsCalls == 2, "sample/cache behavior changed");
    Check(logs.Contains("https://127.0.0.1:1001 unavailable: certificate or TLS validation"), "legacy TLS failure changed");
    Check(logs.Single(s => s.StartsWith("[NodeProbe]")).Contains("stage=tlsProbe error=AuthenticationException"), "TLS stage missing");
    Check(!logs.Any(s => s.Contains("do-not-log")), "raw TLS message leaked");
});
await Test("phase diagnostics identify budget expiration and isolate failing logger", async () =>
{
    foreach (bool regionWaits in new[] { true, false })
    {
        var logs = new List<string>();
        await Throws<IOException>(() => OFSFNodeSelector.SelectVerifiedAsync(new[] { Link(1001) }, logs.Add, default,
            async (_, ct) => { if (regionWaits) await Task.Delay(5000, ct); return ""; },
            async (_, ct) => { await Task.Delay(5000, ct); return TimeSpan.Zero; }, TimeSpan.FromMilliseconds(40)));
        Check(logs.Contains("https://127.0.0.1:1001 unavailable: timeout"), "legacy timeout missing");
        Check(logs.Single(s => s.StartsWith("[NodeProbe]")).Contains("stage=" + (regionWaits ? "regionProbe" : "tlsProbe")), "timeout stage wrong");
    }
    await Throws<IOException>(() => OFSFNodeSelector.SelectVerifiedAsync(new[] { Link(1001) }, _ => throw new Exception(), default,
        (_, _) => Task.FromException<string>(new IOException("hidden")), (_, _) => Task.FromResult(TimeSpan.Zero), TimeSpan.FromSeconds(1)));
});
await Test("failure chain diagnostics bounded and canceled caller not relabeled unavailable", async () =>
{
    Exception chain = new SocketException((int)SocketError.ConnectionRefused);
    for (int i = 0; i < 20; i++) chain = new IOException("never-log", chain);
    var logs = new List<string>();
    await Throws<IOException>(() => Select(new[] { Link(1001) }, (_, _) => Task.FromException<TimeSpan>(chain), log: logs.Add));
    var detail = logs.Single(s => s.StartsWith("[NodeProbe]"));
    Check(detail.Split("error=").Length == 9 && detail.Contains("stage=probe"), "chain not capped at eight");
    using var cts = new CancellationTokenSource(30); logs.Clear();
    await Throws<OperationCanceledException>(() => Select(new[] { Link(1001) }, async (_, ct) =>
        { await Task.Delay(5000, ct); return TimeSpan.Zero; }, cts.Token, logs.Add));
    Check(logs.Count == 0, "caller cancellation relabeled node failure");
});
Console.WriteLine($"All {passed} NodeSelector checks passed. No accounts were accessed.");
if (args.Contains("--probe-defaults"))
{
    var watch = Stopwatch.StartNew();
    try
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(9));
        var selected = await OFSFNodeSelector.SelectAsync(OFSFNodeSelector.DefaultLinks, Console.WriteLine, cancel.Token);
        Console.WriteLine("Public probe selected " + selected.Origin.GetLeftPart(UriPartial.Authority));
    }
    catch (Exception ex) when (ex is IOException || ex is OperationCanceledException)
    {
        Console.WriteLine("Public probe failed: " + (ex is OperationCanceledException ? "cancelled" : ex.Message));
        Environment.ExitCode = 2;
    }
    Console.WriteLine("Public probe elapsed " + watch.Elapsed.TotalSeconds.ToString("F2", System.Globalization.CultureInfo.InvariantCulture) + " s");
}
