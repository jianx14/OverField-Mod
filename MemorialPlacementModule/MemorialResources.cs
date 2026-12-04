using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace MemorialPlacementModule;

/// <summary>Module-local adapter to the existing TcpFileServer ordinary file route.</summary>
internal sealed class MemorialResources
{
    internal const string ConfigPath = "Resources/memorial/placement.json";
    internal const int MaxConfigBytes = 65536;
    internal const int MaxBundleBytes = 256 * 1024 * 1024;
    private readonly string[] _endpoints;
    private readonly string _cache;
    internal MemorialResources(string[] endpoints, string cache) { _endpoints = (string[])endpoints.Clone(); _cache = cache; }

    internal async Task<PreparedMemorial> PrepareAsync(CancellationToken token)
    {
        var errors = new List<string>();
        foreach (var endpoint in _endpoints)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var bytes = await GetBytesAsync(endpoint, ConfigPath, MaxConfigBytes, token).ConfigureAwait(false);
                var config = MemorialConfig.Parse(new UTF8Encoding(false, true).GetString(bytes));
                if (!config.Enabled) return new PreparedMemorial(config, "");
                Directory.CreateDirectory(_cache);
                var destination = Path.Combine(_cache, config.Sha256 + ".bundle");
                if (File.Exists(destination) && await HashMatchesAsync(destination, config.Sha256, token).ConfigureAwait(false))
                    return new PreparedMemorial(config, destination);
                var temp = Path.Combine(_cache, Guid.NewGuid().ToString("N") + ".download");
                try
                {
                    await DownloadAsync(endpoint, "Resources/" + config.Bundle, MaxBundleBytes, temp, token).ConfigureAwait(false);
                    if (!await HashMatchesAsync(temp, config.Sha256, token).ConfigureAwait(false)) throw new InvalidDataException("墓碑bundle SHA256校验失败");
                    token.ThrowIfCancellationRequested();
                    File.Move(temp, destination, true);
                    return new PreparedMemorial(config, destination);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception ex) { errors.Add(endpoint + ": " + ex.Message); }
        }
        throw new IOException("无法准备墓碑资源：" + (_endpoints.Length == 0 ? "未配置LogicUpdater.ServerEndpoints" : string.Join("; ", errors)));
    }

    internal static async Task<bool> HashMatchesAsync(string path, string expected, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        if (stream.Length <= 0 || stream.Length > MaxBundleBytes) return false;
        using var sha = SHA256.Create();
        var hash = await sha.ComputeHashAsync(stream, token).ConfigureAwait(false);
        return string.Equals(Convert.ToHexString(hash), expected, StringComparison.OrdinalIgnoreCase);
    }

    internal static async Task<byte[]> GetBytesAsync(string endpoint, string path, int limit, CancellationToken token)
    {
        using var output = new MemoryStream();
        await TransferAsync(endpoint, path, limit, output, token).ConfigureAwait(false);
        return output.ToArray();
    }
    private static async Task DownloadAsync(string endpoint, string path, int limit, string file, CancellationToken token)
    {
        await using var output = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
        await TransferAsync(endpoint, path, limit, output, token).ConfigureAwait(false);
        await output.FlushAsync(token).ConfigureAwait(false);
    }
    private static async Task TransferAsync(string endpoint, string path, int limit, Stream output, CancellationToken token)
    {
        if (!Uri.TryCreate("tcp://" + endpoint, UriKind.Absolute, out var uri) || uri.Port < 1 || uri.Port > 65535 || string.IsNullOrWhiteSpace(uri.Host))
            throw new InvalidDataException("无效热更新地址：" + endpoint);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(120));
        var ct = deadline.Token;
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(uri.Host, uri.Port, ct).ConfigureAwait(false);
            using var stream = client.GetStream();
            var name = Encoding.UTF8.GetBytes(path);
            if (name.Length == 0 || name.Length > 4096) throw new InvalidDataException("请求路径长度无效");
            var prefix = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(prefix, name.Length);
            await stream.WriteAsync(prefix, ct).ConfigureAwait(false);
            await stream.WriteAsync(name, ct).ConfigureAwait(false);
            var header = new byte[5];
            await ReadExactAsync(stream, header, ct).ConfigureAwait(false);
            var count = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
            if (header[0] > 2 || count < 0 || count > (header[0] == 0 ? limit : 4096) || header[0] == 1 && count != 0)
                throw new InvalidDataException("非法资源响应长度/状态");
            if (header[0] != 0)
            {
                var message = new byte[count];
                await ReadExactAsync(stream, message, ct).ConfigureAwait(false);
                throw new IOException($"{path} status={header[0]} {Encoding.UTF8.GetString(message)}");
            }
            if (count == 0) throw new InvalidDataException("资源响应为空");
            var buffer = new byte[65536];
            while (count > 0)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, count)), ct).ConfigureAwait(false);
                if (read == 0) throw new EndOfStreamException("资源响应截断");
                await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                count -= read;
            }
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        { throw new TimeoutException(endpoint + " " + path + " 下载超时（120秒）", ex); }
    }
    private static async Task ReadExactAsync(Stream stream, byte[] data, CancellationToken token)
    {
        var offset = 0;
        while (offset < data.Length)
        {
            var read = await stream.ReadAsync(data.AsMemory(offset), token).ConfigureAwait(false);
            if (read == 0) throw new EndOfStreamException("资源响应截断");
            offset += read;
        }
    }
}
