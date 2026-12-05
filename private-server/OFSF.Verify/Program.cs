using System.IO.Pipes;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using OverField.PrivateServer;

internal static class Program
{
    private static void Check(bool ok, string message) { if (!ok) throw new Exception(message); }
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args.Contains("--real")) await RealAsync();
            else { await RegistrationTests.RunAsync(); await MirrorTests.RunAsync(); await DiagnosticAsync(); await NativeBoundsAsync(); await NegativeTlsAsync(); }
            Console.WriteLine("PASS OFSF verification");
            return 0;
        }
        catch (Exception ex)
        {
            // Never print exception messages, server bodies, passwords or tickets.
            Console.Error.WriteLine("FAIL OFSF verification (" + ex.GetType().Name + ")");
            if (!args.Contains("--real")) Console.Error.WriteLine(ex.StackTrace);
            return 1;
        }
    }
    private static string Env(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } value
        ? value : throw new InvalidOperationException("Missing environment configuration");

    private static async Task RealAsync()
    {
        string endpoint = Env("OFSF_ENDPOINT"), username = Env("OFSF_USERNAME"), password = Env("OFSF_PASSWORD");
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException();
        string pipeName = "ofsf-verify-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.Out, 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        var writer = Task.Run(async () =>
        {
            await pipe.WaitForConnectionAsync(deadline.Token);
            await pipe.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new { username, password }), deadline.Token);
            pipe.Dispose();
        });
        using var client = new OFSFClient(endpoint, @"\\.\pipe\" + pipeName);
        // Exactly ONE active password login; no retries or account API probes.
        var login = await client.LoginAsync();
        await writer;
        Check(login.UserName == username && login.Uid.StartsWith("ofp_") && login.GatewayToken.StartsWith("oft_"), "Identity mapping failed");
        Console.WriteLine("PASS real ACCOUNT login + launch");
        int port = client.StartGameBridge();
        Check(port > 0 && port == client.StartGameBridge(), "Bridge start failed");
        using var game = new TcpClient(); await game.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
        await game.GetStream().WriteAsync(Frame(login.GatewayToken), deadline.Token);
        var size = new byte[2]; await Exact(game.GetStream(), size, deadline.Token);
        int length = (size[0] << 8) | size[1]; Check(length > 0 && length <= 128, "Response header bound");
        byte[] head = new byte[length]; await Exact(game.GetStream(), head, deadline.Token);
        var header = Fields(head);
        Check(header.GetValueOrDefault(2u) == 1002 && header.GetValueOrDefault(3u) == 0 && header.GetValueOrDefault(4u) <= 4096, "Unexpected game response");
        byte[] body = new byte[(int)header.GetValueOrDefault(4u)]; await Exact(game.GetStream(), body, deadline.Token);
        var response = Fields(body);
        Check(response.GetValueOrDefault(1u) == 1 && response.GetValueOrDefault(2u) > 0, "Native verify rejected");
        Console.WriteLine("PASS real GAME VerifyLoginTokenRsp status=1 and user_id present; no PlayerLogin sent");
    }

    // PacketHead(packet_id=7,msg_id=1001,body_len=49), VerifyLoginTokenReq field3 only.
    private static byte[] Frame(string ticket) => new byte[] { 0, 7, 8, 7, 16, 233, 7, 32, 49, 26, 47 }
        .Concat(Encoding.ASCII.GetBytes(ticket)).ToArray();

    private static async Task NativeBoundsAsync()
    {
        var method = typeof(OFSFClient).GetMethod("ReadLoginFrameAsync", BindingFlags.NonPublic | BindingFlags.Static)!;
        async Task<(uint, string)> Read(byte[] bytes) => await (Task<(uint, string)>)method.Invoke(null, new object[] { new MemoryStream(bytes), CancellationToken.None })!;
        string ticket = "oft_" + new string('c', 43);
        var good = await Read(Frame(ticket)); Check(good.Item1 == 7 && good.Item2 == ticket, "Native decode failed");
        var invalid = new List<byte[]> { new byte[] { 0, 129 }, new byte[] { 0, 0 }, Frame(ticket)[..^1] };
        byte[] compressed = Frame(ticket); compressed[1] = 9;
        invalid.Add(compressed.Take(9).Concat(new byte[] { 24, 1 }).Concat(compressed.Skip(9)).ToArray());
        invalid.Add(new byte[] { 0, 8, 8, 7, 16, 233, 7, 32, 129, 32 }); // body 4097
        foreach (var bytes in invalid)
        {
            bool failed = false; try { await Read(bytes); } catch (IOException) { failed = true; }
            Check(failed, "Malformed native login accepted");
        }
        // Concurrent unauthenticated connections must be closed without any remote login.
        using var client = new OFSFClient("https://localhost:1", "unused-account.json");
        int port = client.StartGameBridge(); Check(port == client.StartGameBridge(), "Non-idempotent bridge");
        await Task.WhenAll(Enumerable.Range(0, 4).Select(async _ =>
        {
            using var local = new TcpClient(); await local.ConnectAsync(IPAddress.Loopback, port);
            await local.GetStream().WriteAsync(Frame(ticket));
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Check(await local.GetStream().ReadAsync(new byte[1], timeout.Token) == 0, "Unauthenticated bridge accepted");
        }));
        client.Dispose(); client.Dispose();
        bool disposed = false; try { client.StartGameBridge(); } catch (ObjectDisposedException) { disposed = true; }
        Check(disposed, "Dispose state");
        Console.WriteLine("PASS native bounds/truncation/compression rejection, concurrent fail-closed bridge, Dispose");
    }

    private static async Task DiagnosticAsync()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "ofsf-diagnostic-" + Guid.NewGuid().ToString("N") + ".json");
        var messages = new List<string>();
        try
        {
            using var client = new OFSFClient("https://localhost:1", path, messages.Add);
            await File.WriteAllTextAsync(path, "{\"username\":\"\",\"password\":\"private-fixture-value\"}");
            try { await client.LoginAsync(); throw new Exception("Missing username accepted"); } catch (InvalidOperationException) { }
            Check(messages.SequenceEqual(new[] {
                "OF-SF account file requires nonempty username and password.",
                "[Account] stage=account-file-read error=InvalidOperationException hresult=80131509"
            }), "Missing-field safe message and account stage/type diagnostic");
            // A BOM must not turn a valid account into a JSON error; the endpoint guard should run.
            await File.WriteAllTextAsync(path, "{\"endpoint\":\"https://other.invalid\",\"username\":\"fixture\",\"password\":\"private-fixture-value\"}", new UTF8Encoding(true));
            try { await client.LoginAsync(); throw new Exception("Endpoint mismatch accepted"); } catch (InvalidOperationException) { }
            Check(messages.Skip(2).SequenceEqual(new[] {
                "OF-SF account endpoint does not match OFSFEndpoint in private-server.json.",
                "[Account] stage=account-file-read error=InvalidOperationException hresult=80131509"
            }), "Endpoint safe message and account stage/type diagnostic");
            Check(messages.All(m => !m.Contains("private-fixture-value") && !m.Contains("other.invalid") &&
                !m.Contains("fixture") && !m.Contains(path)), "Diagnostic contains account data");
            using var brokenLogger = new OFSFClient("https://localhost:1", path, _ => throw new Exception("logger error"));
            try { await brokenLogger.LoginAsync(); throw new Exception("Endpoint mismatch accepted"); }
            catch (InvalidOperationException ex) { Check(ex.Message.StartsWith("OF-SF account endpoint"), "Logger changed failure behavior"); }
            Console.WriteLine("PASS safe missing-field/endpoint diagnostics, BOM account input, failing logger isolation");
        }
        finally { if (File.Exists(path)) File.Delete(path); }
    }

    private static async Task NegativeTlsAsync()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder(); san.AddDnsName("localhost"); req.CertificateExtensions.Add(san.Build());
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var listener = new TcpListener(IPAddress.Loopback, 0); listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        string path = Path.Combine(AppContext.BaseDirectory, "ofsf-fixture-" + Guid.NewGuid().ToString("N") + ".json");
        // Artificial fixture credentials only. Real mode uses a named pipe and never writes credentials.
        await File.WriteAllTextAsync(path, "{\"username\":\"fixture\",\"password\":\"fixture-only\"}");
        var server = Task.Run(async () =>
        {
            using var tcp = await listener.AcceptTcpClientAsync(stop.Token);
            using var tls = new SslStream(tcp.GetStream());
            try
            {
                await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, stop.Token);
                int count = await tls.ReadAsync(new byte[1], stop.Token);
                Check(count == 0, "Credentials sent before certificate validation");
            }
            catch (Exception ex) when (ex is IOException or AuthenticationException or OperationCanceledException) { }
        });
        try
        {
            using var client = new OFSFClient("https://localhost:" + port, path);
            bool failed = false; try { await client.LoginAsync(); } catch (HttpRequestException) { failed = true; }
            Check(failed, "Untrusted certificate accepted");
            await server;
            Console.WriteLine("PASS untrusted TLS rejected before credentials; no trust store changes");
        }
        finally { stop.Cancel(); listener.Stop(); File.Delete(path); }
    }

    private static Dictionary<uint, ulong> Fields(byte[] bytes)
    {
        var result = new Dictionary<uint, ulong>();
        for (int p = 0; p < bytes.Length;)
        {
            ulong tag = Varint(bytes, ref p); uint field = (uint)(tag >> 3);
            switch (tag & 7)
            {
                case 0: result[field] = Varint(bytes, ref p); break;
                case 1: p += 8; break;
                case 2: int n = checked((int)Varint(bytes, ref p)); p = checked(p + n); break;
                case 5: p += 4; break;
                default: throw new IOException();
            }
            if (p > bytes.Length) throw new IOException();
        }
        return result;
    }
    private static ulong Varint(byte[] bytes, ref int p)
    {
        ulong value = 0;
        for (int s = 0; s < 64; s += 7)
        {
            if (p >= bytes.Length) throw new IOException();
            byte b = bytes[p++]; value |= (ulong)(b & 127) << s;
            if ((b & 128) == 0) return value;
        }
        throw new IOException();
    }
    private static async Task Exact(Stream stream, byte[] bytes, CancellationToken ct)
    {
        int offset = 0;
        while (offset < bytes.Length)
        {
            int count = await stream.ReadAsync(bytes.AsMemory(offset), ct);
            if (count == 0) throw new IOException(); offset += count;
        }
    }
}
