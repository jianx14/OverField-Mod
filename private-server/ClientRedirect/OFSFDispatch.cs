using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OverField.PrivateServer;

/// <summary>Read-only, loopback-only OF_SF discovery and active YooAsset resource mirror.</summary>
public sealed class OFSFDispatch : IDisposable
{
    private const string Prefix = "PackageManifest_DefaultPackage";
    // Exact program identities from upstream channel_policy.py; never infer a channel from a prefix.
    private sealed record Channel(string Name, string Build, bool EmptyLoginList = false);
    private static readonly Channel[] Channels = {
        new("taptap", "2026-10-21-14-05-50"), new("bilibili", "2026-10-21-14-06-13", EmptyLoginList: true)
    };
    // Original resource identities from the companion client_build_catalog and Bili descriptor.
    // Recognition alone cannot authorize another resource edition or launcher-generated calendar.
    internal sealed record ResourceIdentity(string BaseDigest, string PatchDigest, int BundleCount);
    private static ResourceIdentity OriginalResources(string build, string patch) => (build, patch) switch
    {
        ("2026-10-21-14-05-50", "2026-11-07-22-39-35") => new("cb7dd3bb6e9ed0702ceb3c1ca96f43998d4af904327ba4c349224947d976f8be", "8c467ba267e06ffa4cd6e3dcb2326a6afc403c7f5e1c2dc18bcc1e83410204d9", 8936),
        ("2026-10-21-14-05-50", "2026-11-25-10-44-03") => new("cb7dd3bb6e9ed0702ceb3c1ca96f43998d4af904327ba4c349224947d976f8be", "7c1d25a4b2efcc802a45e841cf95ae8438f317d68dd1e37ce2c6eee8ab707de6", 8936),
        ("2026-10-21-14-05-50", "2026-11-25-19-54-41") => new("cb7dd3bb6e9ed0702ceb3c1ca96f43998d4af904327ba4c349224947d976f8be", "c5c6219f13c7cbac864e4cb04929979997fbe22e0d137ce5023edc89f52668c5", 8936),
        ("2026-10-21-14-06-13", "2026-11-25-19-54-31") => new("c2e09ac78f589ca1c84260c25d36cc5eb3534a9a7e1c2b155e5d195f5608c326", "254efb92ca46620ff3ea3d000ea1494c772acaccdaad4f5b48ca0e674c7b464c", 8936),
        _ => throw new InvalidDataException("Unsupported original resource version for this channel. Install matching complete CN 1.1.12 resources; no files are downloaded.")
    };
    private readonly Channel channel;
    public string ProgramBuild => channel.Build;
    public string ChannelName => channel.Name;
    private const int MaxHeaders = 16384, MaxBody = 65536, MaxClients = 8;
    private readonly string root;
    private readonly int gatewayPort;
    private readonly Dictionary<string, Asset> assets = new(StringComparer.Ordinal);
    private readonly CancellationTokenSource stop = new();
    private readonly object sync = new();
    private readonly HashSet<TcpClient> clients = new();
    private TcpListener? listener;
    private Task? acceptTask;
    private bool disposed;
    public string BaseUrl { get; private set; } = "";
    public string CurrentVersion { get; }
    public int BundleCount { get; private set; }
    public int MissingBundleCount { get; private set; }
    private sealed record Asset(string Path, long Size, string Digest, bool Bundle, byte[]? Content = null);
    public bool RestoredCharacterResources { get; private set; }

    private readonly Func<string, CancellationToken, Task<byte[]?>>? photoFetcher;
    public OFSFDispatch(string gameRoot, int gatewayPort) : this(gameRoot, gatewayPort, null, null) { }
    public OFSFDispatch(string gameRoot, int gatewayPort, Func<string, CancellationToken, Task<byte[]?>> photoFetcher)
        : this(gameRoot, gatewayPort, null, photoFetcher) { }

    // Synthetic fixtures supply trusted digests without weakening the public production constructor.
    internal OFSFDispatch(string gameRoot, int gatewayPort, ResourceIdentity? fixtureIdentity,
        Func<string, CancellationToken, Task<byte[]?>>? photoFetcher = null)
    {
        if (gatewayPort < 1 || gatewayPort > 65535) throw new ArgumentOutOfRangeException(nameof(gatewayPort));
        this.gatewayPort = gatewayPort;
        this.photoFetcher = photoFetcher;
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(gameRoot));
        EnsureSafe(root);
        string build = ReadText(Path.Combine(root, "version"));
        if (build == "2026-10-24-12-00-58")
            throw new InvalidDataException("Steam international 1.0.9 is unsupported by OF_SF. Use TapTap or Bilibili CN 1.1.12 instead.");
        channel = Channels.SingleOrDefault(c => c.Build == build)
            ?? throw new InvalidDataException("Unsupported program build. Only TapTap and Bilibili CN 1.1.12 can mount local resources.");
        string data = Path.Combine(root, "launcher_Data");
        string cache = Path.Combine(data, "yoo", "DefaultPackage");
        string streaming = Path.Combine(data, "StreamingAssets", "yoo", "DefaultPackage");
        string manifests = Path.Combine(cache, "ManifestFiles");
        string versionFile = Path.Combine(manifests, Prefix + ".version");
        // HostPlayMode selection is authoritative. CN clients require the installed cache;
        // never guess a version or substitute packaged/foreign-channel resources.
        string selectedPatch = ReadText(versionFile);
        var restored = fixtureIdentity == null ? OFSFHiddenCharacters.For(build, selectedPatch) : null;
        string patch = restored?.BaseVersion ?? selectedPatch;
        var original = OriginalResources(build, patch); // Policy is enforced even in synthetic fixtures.
        var identity = fixtureIdentity ?? original;
        if (restored != null)
        {
            if (restored.BaseManifestSha256 != identity.PatchDigest) throw new InvalidDataException("Hidden character resource edition mismatch.");
            foreach (var item in restored.Baseline) AddMemory(item.Key, item.Value);
        }
        AddMetadata(versionFile);
        byte[] active;
        string activeName = Prefix + "_" + patch + ".bytes";
        if (restored != null) active = restored.Baseline[activeName];
        else active = AddManifest(manifests, patch, identity.PatchDigest);
        AddManifest(streaming, channel.Build, identity.BaseDigest);
        CurrentVersion = channel.Build + "_" + patch;
        // YooAsset file table: bundle name, flags, 32-byte content MD5, CRC32, UInt64 size.
        string table = Encoding.Latin1.GetString(active);
        var entries = Regex.Matches(table, @"\.bundle[\s\S]{4}\x20\x00([a-f0-9]{32})\x08\x00[a-f0-9]{8}([\s\S]{8})");
        if (entries.Count != identity.BundleCount) throw new InvalidDataException("Active manifest bundle count does not match this resource edition.");
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match entry in entries)
        {
            string digest = entry.Groups[1].Value;
            if (!seen.Add(digest)) throw new InvalidDataException("Duplicate active bundle digest.");
            ulong rawSize = BinaryPrimitives.ReadUInt64LittleEndian(Encoding.Latin1.GetBytes(entry.Groups[2].Value));
            if (rawSize > long.MaxValue) throw new InvalidDataException("Invalid bundle size.");
            long size = (long)rawSize;
            string name = digest + ".bundle";
            string cached = Path.Combine(cache, "CacheFiles", digest[..2], digest, "__data");
            string packaged = Path.Combine(streaming, name);
            string? found = FindBundle(cached, packaged, size);
            BundleCount++;
            if (assets.TryGetValue(name, out var embedded) && embedded.Content != null)
            {
                if (embedded.Size != size || embedded.Digest != digest) throw new InvalidDataException("Restored baseline bundle mismatch.");
                continue;
            }
            if (found == null) { MissingBundleCount++; continue; }
            assets.Add(name, new Asset(found, size, digest, true));
        }
        if (MissingBundleCount != 0) throw new InvalidDataException("Complete installed resources are required; active bundles are missing or wrong-sized. No files are downloaded.");
        if (restored != null)
        {
            foreach (var item in restored.Public) AddMemory(item.Key, item.Value);
            CurrentVersion = build + "_" + restored.Version;
            BundleCount += restored.Public.Keys.Count(n => n.EndsWith(".bundle", StringComparison.Ordinal)) - 1;
            RestoredCharacterResources = true;
        }
    }

    private void AddMemory(string name, byte[] bytes)
    {
        bool bundle = name.EndsWith(".bundle", StringComparison.Ordinal);
        string digest = Convert.ToHexString(bundle ? MD5.HashData(bytes) : SHA256.HashData(bytes)).ToLowerInvariant();
        assets[name] = new Asset(name, bytes.Length, digest, bundle, bytes);
    }

    public void Start()
    {
        lock (sync)
        {
            if (disposed) throw new ObjectDisposedException(nameof(OFSFDispatch));
            if (listener != null) return;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start(MaxClients);
            BaseUrl = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
            acceptTask = AcceptLoop(listener);
        }
    }

    private async Task AcceptLoop(TcpListener server)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await server.AcceptTcpClientAsync(stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { break; }
            catch (ObjectDisposedException) { break; }
            lock (sync)
            {
                if (disposed || clients.Count >= MaxClients) { client.Dispose(); continue; }
                clients.Add(client);
            }
            _ = Serve(client);
        }
    }

    private async Task Serve(TcpClient client)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        CancellationToken ct = timeout.Token;
        try
        {
            using NetworkStream output = client.GetStream();
            byte[] header = new byte[MaxHeaders];
            int used = 0;
            // Read precisely through CRLFCRLF: no unbounded buffering of request data.
            while (used < header.Length)
            {
                if (await output.ReadAsync(header.AsMemory(used, 1), ct).ConfigureAwait(false) == 0) return;
                used++;
                if (used >= 4 && header[used - 4] == 13 && header[used - 3] == 10 && header[used - 2] == 13 && header[used - 1] == 10) break;
            }
            if (used == header.Length) { await Reply(output, 431, new { error = "headers too large" }, false, ct); return; }
            string[] lines = Encoding.ASCII.GetString(header, 0, used).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] request = lines[0].Split(' ');
            if (request.Length != 3 || request[2] is not ("HTTP/1.1" or "HTTP/1.0") || request[1].Length > 4096)
            { await Reply(output, 400, new { error = "bad request" }, false, ct); return; }
            string method = request[0]; bool head = method == "HEAD";
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string line in lines.Skip(1).Where(x => x.Length != 0))
            {
                int colon = line.IndexOf(':');
                if (colon <= 0 || char.IsWhiteSpace(line[0]) || !headers.TryAdd(line[..colon], line[(colon + 1)..].Trim()))
                { await Reply(output, 400, new { error = "bad headers" }, head, ct); return; }
            }
            long bodyLength = 0;
            if (headers.ContainsKey("Transfer-Encoding") || (headers.TryGetValue("Content-Length", out string? cl) &&
                (!long.TryParse(cl, NumberStyles.None, CultureInfo.InvariantCulture, out bodyLength) || bodyLength > MaxBody)))
            { await Reply(output, 413, new { error = "unsupported body" }, head, ct); return; }
            if (headers.ContainsKey("Authorization") || headers.ContainsKey("Proxy-Authorization") || headers.ContainsKey("Cookie"))
            { await Reply(output, 403, new { error = "credentials not accepted" }, head, ct); return; }
            // Drain only a declared, bounded body to avoid TCP reset on close. Never parse or retain it.
            if (bodyLength > 0)
            {
                if (headers.TryGetValue("Expect", out string? expect) && expect.Equals("100-continue", StringComparison.OrdinalIgnoreCase))
                    await output.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 100 Continue\r\n\r\n"), ct);
                byte[] discard = new byte[4096];
                while (bodyLength > 0)
                {
                    int n = await output.ReadAsync(discard.AsMemory(0, (int)Math.Min(bodyLength, discard.Length)), ct);
                    if (n == 0) return;
                    bodyLength -= n;
                }
                Array.Clear(discard, 0, discard.Length);
            }
            if (request[1].StartsWith("/private-game/photos/", StringComparison.Ordinal))
            {
                string leaf = request[1][21..];
                string code = leaf.StartsWith("thumb/", StringComparison.Ordinal) ? leaf[6..] : leaf;
                if (!Regex.IsMatch(code, @"\A[1-9][0-9]{0,18}\z") || !long.TryParse(code, out _) || photoFetcher == null)
                { await Reply(output, 404, new { error = "photo not found" }, head, ct); return; }
                if (method is not ("GET" or "HEAD") || headers.ContainsKey("Content-Length") || headers.ContainsKey("Range"))
                { await Reply(output, 405, new { error = "unsupported photo request" }, head, ct); return; }
                byte[]? photo;
                try
                {
                    using var photoTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    photoTimeout.CancelAfter(TimeSpan.FromSeconds(15));
                    photo = await photoFetcher("/private/photos/" + leaf, photoTimeout.Token).WaitAsync(photoTimeout.Token).ConfigureAwait(false);
                    if (photo != null && (photo.Length < 12 || photo.Length > 2 * 1024 * 1024 ||
                        Encoding.ASCII.GetString(photo, 0, 4) != "RIFF" || Encoding.ASCII.GetString(photo, 8, 4) != "WEBP"))
                        throw new InvalidDataException("Invalid photo");
                }
                catch (Exception)
                { await Reply(output, 503, new { error = "photo unavailable" }, head, ct); return; }
                if (photo == null) { await Reply(output, 404, new { error = "photo not found" }, head, ct); return; }
                await output.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: image/webp\r\nContent-Length: {photo.Length}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n"), ct);
                if (!head) await output.WriteAsync(photo, ct);
                return;
            }
            string route = request[1].Split('?')[0];
            // Reject encoding rather than normalize it; the complete resource surface uses ASCII leaves.
            if (!route.StartsWith('/') || route.Contains('%') || route.Contains('\\') || route.Contains("..") || route.Any(c => c < 32))
            { await Reply(output, 404, new { error = "not found" }, head, ct); return; }
            if (route.StartsWith("/private-game/", StringComparison.Ordinal)) route = route[13..];
            if (route.StartsWith("/Resources/", StringComparison.Ordinal))
            {
                if (method is not ("GET" or "HEAD")) { await Reply(output, 405, new { error = "method not allowed" }, head, ct); return; }
                string resourcePrefix = "/Resources/" + channel.Build + "/";
                string name = route.StartsWith(resourcePrefix, StringComparison.Ordinal) ? route[resourcePrefix.Length..] : "";
                if (!assets.TryGetValue(name, out Asset? asset)) { await Reply(output, 404, new { error = "resource not found" }, head, ct); return; }
                await Resource(output, asset, headers.GetValueOrDefault("Range"), head, ct);
                return;
            }
            object? body = Dispatch(route);
            if (body == null) { await Reply(output, 404, new { error = "not found" }, head, ct); return; }
            if (method is not ("POST" or "GET" or "HEAD")) { await Reply(output, 405, new { error = "method not allowed" }, head, ct); return; }
            // Public discovery never parses, echoes, persists or logs a player's body/token.
            await Reply(output, 200, body, head, ct);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException) { }
        finally { lock (sync) clients.Remove(client); client.Dispose(); }
    }

    private object? Dispatch(string route) => route switch
    {
        "/dispatch/get_login_url_list" => new { LoginUrlList = channel.EmptyLoginList ? Array.Empty<object>() : new object[] { new { loginUrl = BaseUrl, name = "本地区服" } } },
        "/dispatch/get_notice_url_list" => new { data = Array.Empty<object>() },
        "/dispatch/get_notice_list" => new { data = Array.Empty<object>(), serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
        "/dispatch/region_info" => new { status = true, message = "success", gate_tcp_ip = "127.0.0.1", gate_tcp_port = gatewayPort,
            is_server_open = true, text = "", client_log_tcp_ip = "", client_log_tcp_port = 0, currentVersion = CurrentVersion,
            photo_share_cdn_url = BaseUrl + "/private-game/photos" },
        "/dispatch/client_hot_update" => new { status = true, message = "success", hotOssUrl = BaseUrl + "/Resources", currentVersion = CurrentVersion,
            server = "private", server_id = "10001", ssAppId = "",
            ssServerUrl = "", open_gm = false, open_error_log = false,
            open_netConnecting_log = false, ipAddress = "", payUrl = "", isTestServer = false, error_log_level = 2, open_cs = false, serverTime = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() },
        _ => null
    };

    private async Task Resource(NetworkStream output, Asset asset, string? range, bool head, CancellationToken ct)
    {
        Stream file;
        try
        {
            if (asset.Content != null) file = new MemoryStream(asset.Content, writable: false);
            else
            {
                EnsureSafe(asset.Path);
                file = new FileStream(asset.Path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, true);
            }
            try
            {
                if (file.Length != asset.Size) throw new IOException("Changed resource.");
                using HashAlgorithm hash = asset.Bundle ? MD5.Create() : SHA256.Create();
                string digest = Convert.ToHexString(await hash.ComputeHashAsync(file, ct)).ToLowerInvariant();
                if (digest != asset.Digest) throw new IOException("Changed resource.");
                file.Position = 0;
            }
            catch { file.Dispose(); throw; }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { await Reply(output, 404, new { error = "original resource unavailable or changed" }, head, ct); return; }
        using (file)
        {
            long first = 0, last = file.Length - 1; int status = 200;
            if (range != null)
            {
                Match m = Regex.Match(range, @"\Abytes=([0-9]{1,19})-([0-9]{0,19})\z");
                if (!m.Success || !long.TryParse(m.Groups[1].Value, out first) ||
                    (m.Groups[2].Length != 0 && !long.TryParse(m.Groups[2].Value, out last)) || first < 0 || first >= file.Length || last < first)
                { await SendHeader(output, 416, 0, "application/octet-stream", "Content-Range: bytes */" + file.Length + "\r\n", ct); return; }
                last = Math.Min(last, file.Length - 1); status = 206;
            }
            long count = last - first + 1;
            await SendHeader(output, status, count, "application/octet-stream", "Accept-Ranges: bytes\r\n" +
                (status == 206 ? $"Content-Range: bytes {first}-{last}/{file.Length}\r\n" : ""), ct);
            if (head) return;
            file.Position = first;
            byte[] buffer = new byte[65536];
            while (count > 0)
            {
                int n = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(count, buffer.Length)), ct);
                if (n == 0) return;
                await output.WriteAsync(buffer.AsMemory(0, n), ct); count -= n;
            }
        }
    }

    private static async Task Reply(NetworkStream output, int status, object value, bool head, CancellationToken ct)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        await SendHeader(output, status, bytes.Length, "application/json; charset=utf-8", "", ct);
        if (!head) await output.WriteAsync(bytes, ct);
    }
    private static Task SendHeader(NetworkStream output, int status, long length, string type, string extra, CancellationToken ct)
    {
        string reason = status switch { 200 => "OK", 206 => "Partial Content", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found",
            405 => "Method Not Allowed", 413 => "Payload Too Large", 416 => "Range Not Satisfiable", 431 => "Request Header Fields Too Large", _ => "Error" };
        return output.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} {reason}\r\nContent-Type: {type}\r\nContent-Length: {length}\r\n{extra}Connection: close\r\n\r\n"), ct).AsTask();
    }
    private string ReadText(string path) { EnsureSafe(path); return File.ReadAllText(path, Encoding.ASCII).Trim(); }
    private void AddMetadata(string path)
    {
        EnsureSafe(path);
        using var file = File.OpenRead(path);
        using var hash = SHA256.Create();
        assets[Path.GetFileName(path)] = new Asset(path, file.Length, Convert.ToHexString(hash.ComputeHash(file)).ToLowerInvariant(), false);
    }
    private byte[] AddManifest(string directory, string version, string expectedDigest)
    {
        string path = Path.Combine(directory, Prefix + "_" + version + ".bytes");
        EnsureSafe(path);
        byte[] blob = File.ReadAllBytes(path);
        if (!string.Equals(Convert.ToHexString(SHA256.HashData(blob)), expectedDigest, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Unexpected original manifest SHA256 digest.");
        string hashPath = Path.ChangeExtension(path, ".hash");
        if (!string.Equals(ReadText(hashPath), Convert.ToHexString(MD5.HashData(blob)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Active manifest hash mismatch.");
        AddMetadata(path); AddMetadata(hashPath); return blob;
    }
    private string? FindBundle(string cached, string packaged, long size)
    {
        foreach (string path in new[] { cached, packaged })
        {
            try { EnsureSafe(path); if (new FileInfo(path).Length == size) return path; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return null;
    }
    private void EnsureSafe(string path)
    {
        string full = Path.GetFullPath(path);
        if (!full.Equals(root, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException("Resource outside game root.");
        // Check every ancestor, including ancestors of gameRoot; never follow junctions/symlinks.
        for (string? part = full; part != null; part = Path.GetDirectoryName(part))
            if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked resources are not allowed.");
    }
    public void Dispose()
    {
        lock (sync)
        {
            if (disposed) return;
            disposed = true; stop.Cancel(); listener?.Stop();
            foreach (TcpClient client in clients) client.Dispose();
        }
        // Cancellation closes the accept loop and all active transports; no game files are written.
    }
}
