using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ActionHotUpdateModule;

internal sealed record RemoteActions(byte[] Bytes, string Hash, ActionLibrary Library)
{
    private const string ServerDirectory = "Resources/action/";
    private const string CatalogName = "actions.json";
    private static readonly byte[] EmptyCatalog = Encoding.UTF8.GetBytes("{\"schema\":1,\"actions\":[]}");

    internal static RemoteActions Read(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, writable: false);
        var library = ActionLibrary.Read(stream, allowEmpty: true);
        return new RemoteActions(bytes, Convert.ToHexString(SHA256.HashData(bytes)), library);
    }

    internal static RemoteActions ReadCache(string path)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > ActionLibrary.MaxBytes)
            throw new InvalidDataException("缓存目录文件大小非法");
        var bytes = new byte[(int)stream.Length];
        for (int offset = 0; offset < bytes.Length;)
        {
            int count = stream.Read(bytes.AsSpan(offset));
            if (count == 0) throw new EndOfStreamException("动作缓存截断");
            offset += count;
        }
        return Read(bytes);
    }

    internal void SaveCache(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, Bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static async Task<(RemoteActions? Catalog, string? Error)> FetchAsync(
        string[] endpoints, RemoteActions? current, CancellationToken token)
    {
        var errors = new List<string>();
        foreach (var endpoint in endpoints)
        {
            if (token.IsCancellationRequested) return (null, null);
            if (string.IsNullOrWhiteSpace(endpoint)) continue;
            try
            {
                return (await FetchFromAsync(endpoint.Trim(), current, token).ConfigureAwait(false), null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { return (null, null); }
            catch (OperationCanceledException) { errors.Add($"{endpoint} 下载超时"); }
            catch (Exception ex) { errors.Add($"{endpoint} {ex.Message}"); }
        }
        return (null, errors.Count == 0 ? "未配置热更新服务器" : string.Join("；", errors));
    }

    private static async Task<RemoteActions> FetchFromAsync(string endpoint, RemoteActions? current, CancellationToken token)
    {
        if (!Uri.TryCreate("tcp://" + endpoint, UriKind.Absolute, out var uri) || uri.Port is < 1 or > 65535 ||
            string.IsNullOrEmpty(uri.Host) || uri.AbsolutePath is not ("" or "/") ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("地址格式应为 host:port");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        byte[] manifest = await DownloadAsync(uri, ServerDirectory + "manifest.json", 64 * 1024, deadline.Token).ConfigureAwait(false);
        var item = ReadManifest(manifest);
        if (item == null) return Read(EmptyCatalog);
        var (hash, size) = item.Value;
        if (current?.Bytes.Length == size && string.Equals(current.Hash, hash, StringComparison.OrdinalIgnoreCase))
            return current;

        var bytes = await DownloadAsync(uri, ServerDirectory + CatalogName, size, deadline.Token).ConfigureAwait(false);
        if (bytes.Length != size || !string.Equals(Convert.ToHexString(SHA256.HashData(bytes)), hash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("动作文件与清单不符，请重新生成 manifest.json");
        return Read(bytes);
    }

    private static (string Hash, int Size)? ReadManifest(byte[] manifest)
    {
        using var doc = JsonDocument.Parse(manifest, new JsonDocumentOptions { MaxDepth = 8 });
        var root = doc.RootElement;
        if (root.GetProperty("version").GetInt32() != 1)
            throw new InvalidDataException("动作资源清单版本必须为 1");
        var items = root.GetProperty("items");
        if (items.GetArrayLength() == 0) return null;
        (string Hash, int Size)? match = null;
        foreach (var item in items.EnumerateArray())
        {
            if (!string.Equals(item.GetProperty("file").GetString(), CatalogName, StringComparison.Ordinal)) continue;
            var hash = item.GetProperty("hash").GetString();
            int size = item.GetProperty("size").GetInt32();
            if (match != null || hash == null || hash.Length != 64 || !hash.All(Uri.IsHexDigit) ||
                size is < 1 or > ActionLibrary.MaxBytes)
                throw new InvalidDataException("动作资源清单条目非法或重复");
            match = (hash, size);
        }
        return match ?? throw new InvalidDataException($"动作资源清单缺少 {CatalogName}");
    }

    // Same framed TCP request as the host updater. Bound the payload before allocation.
    private static async Task<byte[]> DownloadAsync(Uri uri, string path, int limit, CancellationToken token)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(uri.DnsSafeHost, uri.Port, token).ConfigureAwait(false);
        using var stream = client.GetStream();
        byte[] name = Encoding.UTF8.GetBytes(path), request = new byte[4 + name.Length];
        BinaryPrimitives.WriteInt32BigEndian(request, name.Length);
        name.CopyTo(request, 4);
        await stream.WriteAsync(request.AsMemory(), token).ConfigureAwait(false);
        var header = new byte[5];
        await ReadExactlyAsync(stream, header, token).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
        if (header[0] == 1 && size == 0) throw new FileNotFoundException($"服务器缺少 {path}");
        if (header[0] != 0 || size < 1 || size > limit)
            throw new InvalidDataException($"{path} 响应状态或大小非法");

        var bytes = new byte[size];
        await ReadExactlyAsync(stream, bytes, token).ConfigureAwait(false);
        return bytes;
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken token)
    {
        while (!buffer.IsEmpty)
        {
            int count = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (count == 0) throw new EndOfStreamException("动作文件响应截断");
            buffer = buffer[count..];
        }
    }

}
