using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

int passed = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); Console.WriteLine("PASS " + label); passed++; }
string root = Path.Combine(AppContext.BaseDirectory, "OFSFDispatch.Verify-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    const string patch = "2026-11-25-19-54-41";
    const string prefix = "PackageManifest_DefaultPackage";
    string manifests = Path.Combine(root, "launcher_Data", "yoo", "DefaultPackage", "ManifestFiles");
    Directory.CreateDirectory(manifests);
    File.WriteAllText(Path.Combine(root, "version"), "2026-10-21-14-05-50");
    File.WriteAllText(Path.Combine(manifests, prefix + ".version"), patch);
    byte[] bundle = Encoding.ASCII.GetBytes("verified local bundle content");
    string digest = Convert.ToHexString(MD5.HashData(bundle)).ToLowerInvariant();
    byte[] missing = Encoding.ASCII.GetBytes("missing bundle");
    string missingDigest = Convert.ToHexString(MD5.HashData(missing)).ToLowerInvariant();
    byte[] Entry(string hash, int size) => Encoding.ASCII.GetBytes(".bundleAAAA\x20\x00" + hash + "\x08\x00" + "12345678").Concat(BitConverter.GetBytes((long)size)).ToArray();
    byte[] manifest = Entry(digest, bundle.Length).Concat(Entry(missingDigest, missing.Length)).ToArray();
    string active = Path.Combine(manifests, prefix + "_" + patch);
    File.WriteAllBytes(active + ".bytes", manifest);
    File.WriteAllText(active + ".hash", Convert.ToHexString(MD5.HashData(manifest)).ToLowerInvariant());
    File.WriteAllText(Path.Combine(manifests, prefix + "_2020-01-01-00-00-00.bytes"), "stale");
    string cached = Path.Combine(root, "launcher_Data", "yoo", "DefaultPackage", "CacheFiles", digest[..2], digest, "__data");
    Directory.CreateDirectory(Path.GetDirectoryName(cached)!); File.WriteAllBytes(cached, bundle);
    var fixtureIdentity = ChannelFixtures.Identity(root, manifest, 2);
    try { using var absent = new OFSFDispatch(root, 22102, fixtureIdentity); Check(false, "missing installed bundle rejected at mount"); }
    catch (InvalidDataException) { Check(true, "missing installed bundle rejected at mount"); }
    string missingPath = Path.Combine(root, "launcher_Data", "yoo", "DefaultPackage", "CacheFiles", missingDigest[..2], missingDigest, "__data");
    Directory.CreateDirectory(Path.GetDirectoryName(missingPath)!); File.WriteAllBytes(missingPath, missing);
    int photoCalls = 0; string? photoPath = null;
    byte[] photoBytes = Encoding.ASCII.GetBytes("RIFFxxxxWEBPfixture");
    async Task<byte[]?> Photo(string path, CancellationToken ct)
    {
        await Task.Yield(); photoCalls++; photoPath = path;
        if (path.EndsWith("/2")) return null;
        if (path.EndsWith("/3")) throw new IOException("secret upstream response");
        if (path.EndsWith("/4")) return new byte[2 * 1024 * 1024 + 1];
        return photoBytes;
    }
    using var dispatch = new OFSFDispatch(root, 22102, fixtureIdentity, Photo);
    dispatch.Start(); dispatch.Start();
    string origin = dispatch.BaseUrl;
    using var http = new HttpClient { BaseAddress = new Uri(origin), Timeout = TimeSpan.FromSeconds(10) };
    Check(dispatch.CurrentVersion == "2026-10-21-14-05-50_" + patch && dispatch.BundleCount == 2 && dispatch.MissingBundleCount == 0, "authoritative HostPlayMode version and missing resource count");
    foreach (string route in new[] { "get_login_url_list", "region_info", "client_hot_update", "get_notice_url_list", "get_notice_list" })
    {
        using var response = await http.PostAsync("/dispatch/" + route, new StringContent("opaque token ignored"));
        Check(response.StatusCode == HttpStatusCode.OK, route);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (route == "region_info") Check(json.RootElement.GetProperty("gate_tcp_port").GetInt32() == 22102 && json.RootElement.GetProperty("currentVersion").GetString() == dispatch.CurrentVersion, "region gateway and exact version");
        if (route == "client_hot_update") Check(json.RootElement.GetProperty("hotOssUrl").GetString() == origin + "/Resources", "local hot update origin");
        if (route.Contains("notice")) Check(json.RootElement.GetProperty("data").GetArrayLength() == 0, "empty notices");
    }
    string resource = "/Resources/2026-10-21-14-05-50/";
    Check(await http.GetStringAsync(resource + prefix + ".version") == patch, "active version bytes");
    Check((await http.GetByteArrayAsync(resource + prefix + "_" + patch + ".bytes")).SequenceEqual(manifest), "active manifest bytes");
    Check((await http.GetByteArrayAsync(resource + digest + ".bundle")).SequenceEqual(bundle), "bundle GET");
    using (var request = new HttpRequestMessage(HttpMethod.Head, resource + digest + ".bundle"))
    using (var response = await http.SendAsync(request)) Check(response.Content.Headers.ContentLength == bundle.Length && (await response.Content.ReadAsByteArrayAsync()).Length == 0, "HEAD length and empty body");
    using (var request = new HttpRequestMessage(HttpMethod.Get, resource + digest + ".bundle"))
    {
        request.Headers.TryAddWithoutValidation("Range", "bytes=3-8");
        using var response = await http.SendAsync(request);
        Check(response.StatusCode == HttpStatusCode.PartialContent && (await response.Content.ReadAsByteArrayAsync()).SequenceEqual(bundle[3..9]), "bounded byte range");
    }
    foreach (string range in new[] { "bytes=999-", "bytes=4-2", "bytes=-4", "bytes=1-2,5-6", "bytes=9999999999999999999-" })
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, resource + digest + ".bundle"); request.Headers.TryAddWithoutValidation("Range", range);
        using var response = await http.SendAsync(request); Check((int)response.StatusCode == 416, "reject range " + range);
    }
    foreach (string leaf in new[] { "unknown.bundle", prefix + "_2020-01-01-00-00-00.bytes", "sub/file", "__data" })
        Check((await http.GetAsync(resource + leaf)).StatusCode == HttpStatusCode.NotFound, "allowlist rejects " + leaf);
    Check((await http.GetByteArrayAsync("/private-game/photos/1")).SequenceEqual(photoBytes) && photoPath == "/private/photos/1", "photo CDN relays exact WebP bytes through bound fetcher");
    using (var request = new HttpRequestMessage(HttpMethod.Head, "/private-game/photos/thumb/1"))
    using (var response = await http.SendAsync(request)) Check(response.Content.Headers.ContentType!.MediaType == "image/webp" && response.Content.Headers.ContentLength == photoBytes.Length && (await response.Content.ReadAsByteArrayAsync()).Length == 0 && photoPath == "/private/photos/thumb/1", "thumbnail HEAD exact path type length without body");
    Check((await http.GetAsync("/private-game/photos/2")).StatusCode == HttpStatusCode.NotFound, "missing photo returns404");
    using (var failed = await http.GetAsync("/private-game/photos/3")) Check((int)failed.StatusCode == 503 && !(await failed.Content.ReadAsStringAsync()).Contains("secret"), "photo errors bounded and sanitized");
    Check((int)(await http.GetAsync("/private-game/photos/4")).StatusCode == 503, "oversize photo rejected");
    int beforeInvalid = photoCalls;
    foreach (string leaf in new[] { "anything", "0", "-1", "01", "9223372036854775808", "1?url=https://example.com", "thumb/", "thumb/1/extra" })
        Check((await http.GetAsync("/private-game/photos/" + leaf)).StatusCode == HttpStatusCode.NotFound, "reject photo path " + leaf);
    Check(photoCalls == beforeInvalid, "invalid photo requests never reach upstream");
    using (var response = await http.PostAsync("/private-game/photos/1", new StringContent("x"))) Check((int)response.StatusCode == 405 && photoCalls == beforeInvalid, "photo writes rejected before fetch");
    using (var request = new HttpRequestMessage(HttpMethod.Post, "/dispatch/region_info"))
    { request.Headers.TryAddWithoutValidation("Authorization", "secret"); using var response = await http.SendAsync(request); Check((int)response.StatusCode == 403, "credential headers rejected"); }
    async Task<int> Raw(string request)
    {
        using var tcp = new TcpClient(); await tcp.ConnectAsync("127.0.0.1", new Uri(origin).Port);
        using var stream = tcp.GetStream(); await stream.WriteAsync(Encoding.ASCII.GetBytes(request));
        using var reader = new StreamReader(stream); string line = (await reader.ReadLineAsync())!; return int.Parse(line.Split(' ')[1]);
    }
    Check(await Raw("GET /Resources/2026-10-21-14-05-50/%2e%2e/version HTTP/1.1\r\nHost: localhost\r\n\r\n") == 404, "encoded traversal rejected");
    Check(await Raw("POST /dispatch/region_info HTTP/1.1\r\nContent-Length: 999999\r\n\r\n") == 413, "bounded body");
    Check(await Raw("POST /dispatch/region_info HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n") == 413, "chunked input rejected");
    Check(await Raw("GET / HTTP/1.1\r\nX: " + new string('x', 16400) + "\r\n\r\n") == 431, "bounded headers");
    File.WriteAllBytes(cached, Enumerable.Repeat((byte)'x', bundle.Length).ToArray());
    Check((await http.GetAsync(resource + digest + ".bundle")).StatusCode == HttpStatusCode.NotFound, "changed bundle MD5 rejected");
    File.WriteAllBytes(cached, bundle);
    // Junctions require no Windows administrator or symbolic-link privilege.
    string digestDirectory = Path.GetDirectoryName(cached)!;
    string linkedTarget = Path.Combine(root, "junction-target");
    Directory.CreateDirectory(linkedTarget); File.WriteAllBytes(Path.Combine(linkedTarget, "__data"), bundle);
    File.Delete(cached); Directory.Delete(digestDirectory);
    var linkCommand = new System.Diagnostics.ProcessStartInfo("cmd.exe") { UseShellExecute = false, CreateNoWindow = true };
    linkCommand.Arguments = $"/c mklink /J \"{digestDirectory}\" \"{linkedTarget}\"";
    using (var process = System.Diagnostics.Process.Start(linkCommand)!) { await process.WaitForExitAsync(); Check(process.ExitCode == 0, "create verification junction"); }
    Check((await http.GetAsync(resource + digest + ".bundle")).StatusCode == HttpStatusCode.NotFound, "in-root junction rejected on live request");
    try { using var linked = new OFSFDispatch(root, 22102, fixtureIdentity); Check(false, "junction excluded during mount"); }
    catch (InvalidDataException) { Check(true, "junction excluded during mount"); }
    // Remove the verified junction itself before recursive fixture cleanup.
    Directory.Delete(digestDirectory);
    var stalled = new List<TcpClient>();
    try
    {
        for (int i = 0; i < 8; i++) { var tcp = new TcpClient(); await tcp.ConnectAsync("127.0.0.1", new Uri(origin).Port); stalled.Add(tcp); }
        using var excess = new TcpClient(); await excess.ConnectAsync("127.0.0.1", new Uri(origin).Port);
        byte[] probe = new byte[1];
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        Check(await excess.GetStream().ReadAsync(probe, deadline.Token) == 0, "concurrency capped at eight clients");
        dispatch.Dispose();
        Check(await stalled[0].GetStream().ReadAsync(probe, deadline.Token) == 0, "dispose closes active connections");
    }
    finally { foreach (var tcp in stalled) tcp.Dispose(); }
    dispatch.Dispose();
    try { using var tcp = new TcpClient(); await tcp.ConnectAsync("127.0.0.1", new Uri(origin).Port); Check(false, "listener closed"); }
    catch (SocketException) { Check(true, "listener closed"); }
}
finally
{
    try { Directory.Delete(root, true); }
    catch (UnauthorizedAccessException) { Console.WriteLine("Fixture cleanup denied by host policy: " + root); }
}
if (args.Length > 0)
{
    using var real = new OFSFDispatch(args[0], 22102); real.Start();
    using var http = new HttpClient { BaseAddress = new Uri(real.BaseUrl) };
    Check((await http.GetStringAsync("/dispatch/region_info")).Contains(real.CurrentVersion), "real installation region version");
    string resources = "/Resources/" + real.ProgramBuild + "/";
    string version = await http.GetStringAsync(resources + "PackageManifest_DefaultPackage.version");
    Check(real.CurrentVersion == real.ProgramBuild + "_" + version.Trim(), "real installation manifest selection");
    byte[] realManifest = await http.GetByteArrayAsync(resources + "PackageManifest_DefaultPackage_" + version.Trim() + ".bytes");
    var realEntry = System.Text.RegularExpressions.Regex.Match(Encoding.Latin1.GetString(realManifest), @"\.bundle[\s\S]{4}\x20\x00([a-f0-9]{32})\x08\x00[a-f0-9]{8}");
    using (var request = new HttpRequestMessage(HttpMethod.Get, resources + realEntry.Groups[1].Value + ".bundle"))
    {
        request.Headers.TryAddWithoutValidation("Range", "bytes=0-15");
        using var response = await http.SendAsync(request);
        Check(response.StatusCode == HttpStatusCode.PartialContent && (await response.Content.ReadAsByteArrayAsync()).Length == 16, "real installation verified bundle range");
    }
    Console.WriteLine($"REAL currentVersion={real.CurrentVersion}; bundles={real.BundleCount}; missing={real.MissingBundleCount}");
}
await ChannelFixtures.Run(Check);
Console.WriteLine($"ALL {passed} CHECKS PASSED");
