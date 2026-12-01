using System.Buffers.Binary;
using System.Net.Sockets;
using System.Text;
using Newtonsoft.Json;
using Chat.Protocol;

namespace EmojiModule;

// Module-local adapter for the hot-update server's framed TCP protocol. No uploads.
internal sealed class ResourceClient
{
    internal sealed class Item
    {
        public string Hash { get; set; } = "";
        public string Name { get; set; } = "";
        public int Size { get; set; }
        public string File { get; set; } = "";
    }
    internal sealed class Catalog
    {
        public int Version { get; set; }
        public string Revision { get; set; } = "";
        public List<Item> Items { get; set; } = new();
        [JsonIgnore] public string Endpoint { get; set; } = "";
        [JsonIgnore] public bool StaticFiles { get; set; }
    }
    private const string Prefix = "@resources/emoji/";
    private const string StaticPrefix = "Resources/emoji/";
    private sealed class ServerReplyException : IOException
    {
        public byte Status { get; }
        public ServerReplyException(string endpoint, string path, byte status)
            : base($"{endpoint} 请求 {path} 被拒绝，状态={status}（1=不存在，2=服务器错误）") => Status = status;
    }
    public static async Task<Catalog> GetCatalogAsync(string[] endpoints, CancellationToken token)
    {
        if (endpoints == null || endpoints.Length == 0) throw new IOException("未配置热更新服务器地址（ServerEndpoints）");
        var failures = new List<string>();
        foreach (string endpoint in endpoints)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                byte[] bytes;
                bool staticFiles = false;
                try { bytes = await GetAsync(endpoint, Prefix + "manifest.json", 65536, token).ConfigureAwait(false); }
                catch (ServerReplyException ex) when (ex.Status == 1)
                {
                    // Older file servers have no virtual resource routes. The operator-generated
                    // manifest uses the same schema plus a validated, single-component file name.
                    bytes = await GetAsync(endpoint, StaticPrefix + "manifest.json", 65536, token).ConfigureAwait(false);
                    staticFiles = true;
                }
                var catalog = JsonConvert.DeserializeObject<Catalog>(new UTF8Encoding(false, true).GetString(bytes)) ?? throw new InvalidDataException("资源清单为空");
                if (catalog.Version != 1 || catalog.Items == null || catalog.Items.Count > 128) throw new InvalidDataException("资源清单版本或数量无效（version 必须为 1，最多 128 项）");
                var hashes = new HashSet<string>();
                foreach (var item in catalog.Items)
                    if (item == null || !EmojiStore.ValidHash(item.Hash) || !hashes.Add(item.Hash) || string.IsNullOrWhiteSpace(item.Name) || item.Name.Length > 64 || item.Name.Any(char.IsControl) || item.Size < 1 || item.Size > EmojiValidation.MaxBytes || staticFiles && !ValidFile(item.File))
                        throw new InvalidDataException("资源清单条目无效（检查哈希、名称、128 KiB 大小限制；静态清单还须含合法图片 file 字段）");
                catalog.Endpoint = endpoint;
                catalog.StaticFiles = staticFiles;
                return catalog;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { failures.Add(endpoint + ": " + ex.Message); }
        }
        throw new IOException("无法获取热更新表情清单；" + string.Join("；", failures));
    }
    private static bool ValidFile(string file)
    {
        if (string.IsNullOrWhiteSpace(file) || file.Length > 255 || file != file.Trim() || file.Any(char.IsControl) ||
            file.IndexOfAny("/\\:<>\"|?*".ToCharArray()) >= 0) return false;
        string ext = Path.GetExtension(file);
        return ext.Equals(".png", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase) || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase);
    }
    public static async Task<byte[]> GetImageAsync(Catalog catalog, Item item, CancellationToken token)
    {
        if (!EmojiStore.ValidHash(item.Hash) || catalog.StaticFiles && !ValidFile(item.File)) throw new InvalidDataException("资源下载路径无效");
        string path = catalog.StaticFiles ? StaticPrefix + item.File : Prefix + item.Hash;
        byte[] data = await GetAsync(catalog.Endpoint, path, item.Size, token).ConfigureAwait(false);
        if (data.Length != item.Size || EmojiValidation.Hash(data) != item.Hash || !EmojiValidation.TryValidate(data, out _)) throw new InvalidDataException("资源图片或哈希校验失败：" + catalog.Endpoint + " " + path);
        return data;
    }
    private static async Task<byte[]> GetAsync(string endpoint, string path, int maxBytes, CancellationToken token)
    {
        if (!Uri.TryCreate("tcp://" + endpoint, UriKind.Absolute, out var uri) || uri.Port < 1 || uri.Port > 65535) throw new InvalidDataException("热更新地址无效：" + endpoint);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, timeout.Token).ConfigureAwait(false);
            using var stream = client.GetStream();
            byte[] name = Encoding.UTF8.GetBytes(path), length = new byte[4]; BinaryPrimitives.WriteInt32BigEndian(length, name.Length);
            await stream.WriteAsync(length, timeout.Token).ConfigureAwait(false); await stream.WriteAsync(name, timeout.Token).ConfigureAwait(false);
            byte[] header = new byte[5]; await ReadAsync(stream, header, timeout.Token).ConfigureAwait(false);
            int size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (header[0] != 0) throw new ServerReplyException(endpoint, path, header[0]);
            if (size < 0 || size > maxBytes) throw new InvalidDataException("资源响应超过大小限制");
            byte[] bytes = new byte[size]; await ReadAsync(stream, bytes, timeout.Token).ConfigureAwait(false); return bytes;
        }
        catch (ServerReplyException) { throw; }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (OperationCanceledException ex) { throw new TimeoutException($"{endpoint} 请求 {path} 超时（30 秒）", ex); }
        catch (Exception ex) when (ex is IOException || ex is SocketException)
        { throw new IOException($"{endpoint} 请求 {path} 失败：{ex.Message}", ex); }
    }
    private static async Task ReadAsync(NetworkStream stream, byte[] bytes, CancellationToken token)
    {
        int offset = 0;
        while (offset < bytes.Length) { int n = await stream.ReadAsync(bytes.AsMemory(offset), token).ConfigureAwait(false); if (n == 0) throw new EndOfStreamException("资源响应截断"); offset += n; }
    }
}
