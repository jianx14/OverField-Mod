using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using EmojiModule;
using Newtonsoft.Json;

internal static class ResourceClientVerification
{
    public static async Task Run(byte[] image, Action<bool, string> check)
    {
        string hash = EmojiStore.Hash(image);
        byte[] Manifest(string file) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(new
        {
            version = 1, revision = hash,
            items = new[] { new { hash, name = "test", size = image.Length, file } }
        }));
        await WithServer(path => path switch
        {
            "@resources/emoji/manifest.json" => (0, Manifest("")),
            var p when p == "@resources/emoji/" + hash => (0, image),
            _ => (1, Array.Empty<byte>())
        }, async (endpoint, _) =>
        {
            var catalog = await ResourceClient.GetCatalogAsync(new[] { endpoint }, CancellationToken.None);
            check(!catalog.StaticFiles && (await ResourceClient.GetImageAsync(catalog, catalog.Items[0], CancellationToken.None)).SequenceEqual(image), "dynamic catalog/hash download preserved");
        });
        await WithServer(path => path switch
        {
            "Resources/emoji/manifest.json" => (0, Manifest("test.png")),
            "Resources/emoji/test.png" => (0, image),
            _ => (1, Array.Empty<byte>())
        }, async (endpoint, _) =>
        {
            var catalog = await ResourceClient.GetCatalogAsync(new[] { endpoint }, CancellationToken.None);
            check(catalog.StaticFiles && (await ResourceClient.GetImageAsync(catalog, catalog.Items[0], CancellationToken.None)).SequenceEqual(image), "old file server static manifest/image fallback");
        });
        foreach (string bad in new[] { "../test.png", "..\\test.png", "C:test.png", "test.txt" })
        {
            await WithServer(path => path == "Resources/emoji/manifest.json" ? ((byte)0, Manifest(bad)) : ((byte)1, Array.Empty<byte>()), async (endpoint, _) =>
            {
                try { await ResourceClient.GetCatalogAsync(new[] { endpoint }, CancellationToken.None); throw new Exception("Unsafe static filename accepted"); }
                catch (IOException ex) { check(ex.Message.Contains(endpoint) && ex.Message.Contains("file"), "reject unsafe static filename: " + bad); }
            });
        }
        await WithServer(_ => (2, Array.Empty<byte>()), async (endpoint, requests) =>
        {
            try { await ResourceClient.GetCatalogAsync(new[] { endpoint }, CancellationToken.None); throw new Exception("Server error accepted"); }
            catch (IOException ex)
            {
                check(ex.Message.Contains(endpoint) && ex.Message.Contains("状态=2") && ex.Message.Contains("@resources/emoji/manifest.json"), "failure reports endpoint, path and server status");
                check(requests.Count == 1, "server error does not trigger static downgrade");
            }
        });
        try { await ResourceClient.GetCatalogAsync(Array.Empty<string>(), CancellationToken.None); throw new Exception("Empty endpoints accepted"); }
        catch (IOException ex) { check(ex.Message.Contains("ServerEndpoints"), "missing endpoint configuration is explicit"); }
    }

    private static async Task WithServer(Func<string, (byte Status, byte[] Payload)> response,
        Func<string, ConcurrentQueue<string>, Task> test)
    {
        using var life = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var requests = new ConcurrentQueue<string>();
        string endpoint = "127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port;
        var server = Task.Run(async () =>
        {
            while (!life.IsCancellationRequested)
            {
                using var client = await listener.AcceptTcpClientAsync(life.Token);
                using var stream = client.GetStream();
                byte[] length = new byte[4];
                await stream.ReadExactlyAsync(length, life.Token);
                int count = BinaryPrimitives.ReadInt32BigEndian(length);
                if (count < 1 || count > 4096) throw new InvalidDataException("Bad test request length");
                byte[] name = new byte[count];
                await stream.ReadExactlyAsync(name, life.Token);
                string path = Encoding.UTF8.GetString(name);
                requests.Enqueue(path);
                var reply = response(path);
                byte[] header = new byte[5]; header[0] = reply.Status;
                BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(1), reply.Payload.Length);
                await stream.WriteAsync(header, life.Token);
                if (reply.Payload.Length != 0) await stream.WriteAsync(reply.Payload, life.Token);
            }
        });
        try { await test(endpoint, requests); }
        finally
        {
            life.Cancel(); listener.Stop();
            try { await server; }
            catch (OperationCanceledException) when (life.IsCancellationRequested) { }
            catch (SocketException) when (life.IsCancellationRequested) { }
        }
    }
}
