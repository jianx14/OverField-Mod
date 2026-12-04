using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using MemorialPlacementModule;

if (args.Length == 2 && args[0] == "--live")
{
    var liveCache = Path.GetFullPath(Path.Combine("tools", "MemorialVerification", "artifacts", "live"));
    var result = await new MemorialResources(new[] { args[1] }, liveCache).PrepareAsync(CancellationToken.None);
    Console.WriteLine($"LIVE PASS endpoint={args[1]} scene={result.Config.Scene} enabled={result.Config.Enabled} position=({result.Config.Position.X},{result.Config.Position.Y},{result.Config.Position.Z}) yaw={result.Config.Yaw} sha256={result.Config.Sha256} prefab={result.Config.Prefab} verified_bundle={result.BundlePath}");
    return;
}
var checks = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL: " + label); checks++; Console.WriteLine("PASS " + label); }
void Reject(string json, string label) { try { MemorialConfig.Parse(json); throw new Exception("accepted invalid configuration"); } catch (Exception ex) when (ex.Message != "accepted invalid configuration") { Check(true, label); } }
var bundle = Encoding.UTF8.GetBytes("standalone SHA256 transport verification fixture");
var sha = Convert.ToHexString(SHA256.HashData(bundle)).ToLowerInvariant();
var json = "{\"scene\":\"FixtureScene\",\"position\":{\"x\":12.5,\"y\":-2,\"z\":33},\"yaw\":90,\"sha256\":\"" + sha + "\"}";
var config = MemorialConfig.Parse(json);
Check(config.Position.X == 12.5f && config.Position.Y == -2 && config.Yaw == 90 && config.Prefab == "assets/memorial/memorial.prefab", "explicit placement and prefab defaults");
Check(config.FaceMaterialNames.SequenceEqual(new[] { "MemorialFace" }), "face material default");
Reject(json.Replace("\"x\":12.5,", ""), "missing coordinate rejected");
Reject(json.Replace("\"yaw\":90", "\"yaw\":90,\"yaw\":180"), "duplicate property rejected");
Reject(json.Replace(sha, "abc"), "invalid SHA256 rejected");
Reject(json.Replace("\"scene\":\"FixtureScene\"", "\"scene\":\"\""), "empty scene rejected");
Reject(json.Replace("\"yaw\":90", "\"yaw\":\"NaN\""), "nonfinite yaw rejected");
Check(!MemorialConfig.ValidBundlePath("memorial/../secret.bundle") && !MemorialConfig.ValidBundlePath("/memorial/a.bundle") && !MemorialConfig.ValidBundlePath("memorial/a:secret.bundle"), "bundle traversal/root/ADS rejected");
using var shutdown = new CancellationTokenSource();
var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
var endpoint = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
var requests = new List<string>();
var fixture = Task.Run(async () =>
{
    try
    {
        while (!shutdown.IsCancellationRequested)
        {
            using var client = await listener.AcceptTcpClientAsync(shutdown.Token);
            using var stream = client.GetStream();
            var length = new byte[4]; await Exact(stream, length, shutdown.Token);
            var pathBytes = new byte[BinaryPrimitives.ReadInt32BigEndian(length)]; await Exact(stream, pathBytes, shutdown.Token);
            var path = Encoding.UTF8.GetString(pathBytes); lock (requests) requests.Add(path);
            var payload = path switch { "Resources/memorial/placement.json" => Encoding.UTF8.GetBytes(json), "Resources/memorial/memorial.bundle" => bundle, _ => Array.Empty<byte>() };
            byte status = path == "missing" ? (byte)1 : (byte)0;
            var header = new byte[5]; header[0] = status;
            BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), path == "oversize" ? int.MaxValue : path == "truncated" ? 12 : payload.Length);
            // Fragment every header byte to prove the client doesn't assume one TCP read per frame.
            foreach (var b in header) await stream.WriteAsync(new[] { b }, shutdown.Token);
            if (payload.Length > 0) await stream.WriteAsync(payload, shutdown.Token);
        }
    }
    catch (OperationCanceledException) when (shutdown.IsCancellationRequested) { }
});
var cache = Path.GetFullPath(Path.Combine("tools", "MemorialVerification", "artifacts", Guid.NewGuid().ToString("N")));
try
{
    var resources = new MemorialResources(new[] { endpoint }, cache);
    var prepared = await resources.PrepareAsync(CancellationToken.None);
    Check(File.Exists(prepared.BundlePath) && await MemorialResources.HashMatchesAsync(prepared.BundlePath, sha, CancellationToken.None), "framed TCP transfer and verified cache activation");
    Check(prepared.Config.Scene == "FixtureScene", "downloaded config parsed");
    await resources.PrepareAsync(CancellationToken.None);
    Check(requests.Count(p => p == "Resources/memorial/memorial.bundle") == 1, "verified cache reused without repeat bundle transfer");
    await File.WriteAllTextAsync(prepared.BundlePath, "corrupt");
    await resources.PrepareAsync(CancellationToken.None);
    Check(requests.Count(p => p == "Resources/memorial/memorial.bundle") == 2, "corrupt cache redownloaded");
    Check(!Directory.EnumerateFiles(cache, "*.download").Any(), "temporary download removed");
    foreach (var path in new[] { "missing", "oversize", "truncated" })
    {
        var rejected = false;
        try { await MemorialResources.GetBytesAsync(endpoint, path, 100, CancellationToken.None); }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException) { rejected = true; }
        Check(rejected, path + " response rejected");
    }
    using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
    var cancellationObserved = false;
    try { await resources.PrepareAsync(cancelled.Token); } catch (OperationCanceledException) { cancellationObserved = true; }
    Check(cancellationObserved, "preparation cancellation honored");
}
finally
{
    shutdown.Cancel(); listener.Stop(); await fixture;
    // cache is an absolute GUID-named directory created only by this verification run.
    if (Directory.Exists(cache)) Directory.Delete(cache, true);
}
RuntimeChecks.Run(Check);
Console.WriteLine($"Memorial verification: {checks} checks passed. Runtime lifecycle uses managed Unity doubles; real renderer behavior requires in-game validation.");
static async Task Exact(Stream stream, byte[] buffer, CancellationToken token)
{
    var offset = 0;
    while (offset < buffer.Length) { var n = await stream.ReadAsync(buffer.AsMemory(offset), token); if (n == 0) throw new EndOfStreamException(); offset += n; }
}
