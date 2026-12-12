using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

var listener = new TcpListener(IPAddress.Loopback, 0);
listener.Start();
int port = ((IPEndPoint)listener.LocalEndpoint).Port;
listener.Stop();
var start = new ProcessStartInfo("dotnet") { UseShellExecute = false };
foreach (string arg in new[] { Path.GetFullPath(args[0]), "--host", "127.0.0.1", "--port", port.ToString(), "--heartbeat", "0" }) start.ArgumentList.Add(arg);
using var server = Process.Start(start) ?? throw new Exception("Cannot start server");
int checks = 0;
void Check(bool condition, string label)
{
    if (!condition) throw new Exception("FAIL: " + label);
    Console.WriteLine("PASS: " + label);
    checks++;
}
try
{
    var clock = Stopwatch.StartNew();
    while (true)
    {
        try { using var probe = new TcpClient(); await probe.ConnectAsync(IPAddress.Loopback, port); break; }
        catch (SocketException) when (clock.Elapsed.TotalSeconds < 10) { await Task.Delay(20); }
    }
    using var a = await Peer.Connect(port, "Alice");
    using var b = await Peer.Connect(port, "Bob");
    using var c = await Peer.Connect(port, "Legacy");
    using var d = await Peer.Connect(port, "Other");
    Peer[] peers = [a, b, c, d];
    foreach (var p in peers[..3]) await p.Ok("JOIN", new { channel = "HomeRoom" });
    await d.Ok("JOIN", new { channel = "OtherRoom" });

    async Task Relay(Peer sender, string channel, string text, int delivered, params Peer[] recipients)
    {
        var result = await sender.Ok("MSG", new { channel, text });
        Check(result.GetProperty("delivered").GetInt32() == delivered, $"delivered={delivered}: {text}");
        foreach (var peer in peers)
        {
            // Sender OK follows all broadcast enqueue operations. A subsequent peer
            // PING is a deterministic barrier behind those messages in its queue.
            await peer.Barrier();
            Check(peer.Messages.SequenceEqual(recipients.Contains(peer) ? new[] { text } : Array.Empty<string>()), $"{peer.Nick} recipients: {text}");
            peer.Messages.Clear();
        }
    }
    async Task Rejected(Peer sender, string channel, string text, string code)
    {
        var result = await sender.Request("MSG", new { channel, text });
        Check(result.Command == "ERR" && result.Body.GetProperty("code").GetString() == code, $"reject {text}: {code}");
        foreach (var peer in peers) { await peer.Barrier(); Check(peer.Messages.Count == 0, $"{peer.Nick} no rejected payload"); peer.Messages.Clear(); }
    }

    await Rejected(a, "HomeRoom", "LH1:unsubscribed", "home_not_subscribed");
    await Rejected(a, "NeverJoined", "LHP1:on", "not_in_channel");
    await Relay(a, "hOmErOoM", "LHP1:on", 0);
    await Relay(a, "HomeRoom", "LHP1:on", 0); // periodic re-declaration is idempotent
    await Relay(b, "HOMEROOM", "LHP1:on", 0);
    await Relay(d, "OtherRoom", "LHP1:on", 0);
    foreach (string prefix in new[] { "LH1:", "LH2:", "LHM1:", "LHMH1:" })
        await Relay(a, "homeroom", prefix + "payload", 1, b);
    await Relay(a, "HomeRoom", "hello 普通聊天", 2, b, c);
    foreach (string text in new[] { "LHP1:ON", " LHP1:on", "LHP1:off ", "lh1:chat", "LHP1:on:extra" })
        await Relay(c, "HomeRoom", text, 2, a, b);
    await Rejected(a, "OtherRoom", "LHP1:on", "not_in_channel");
    await a.Ok("JOIN", new { channel = "OtherRoom" });
    await Rejected(a, "OtherRoom", "LH2:channel-consent-required", "home_not_subscribed");
    await Relay(a, "OtherRoom", "LHP1:on", 0);
    await Relay(a, "OtherRoom", "LH2:cross-channel", 1, d);
    await Relay(b, "HomeRoom", "LHP1:off", 0);
    await Relay(a, "HomeRoom", "LH2:closed", 0);
    await Rejected(b, "HomeRoom", "LHM1:closed-sender", "home_not_subscribed");
    await Relay(b, "HomeRoom", "still chatting", 2, a, c);
    await Relay(b, "HomeRoom", "LHP1:on", 0);
    await Relay(b, "HomeRoom", "LH2:withdraw-before-off", 1, a);
    await Relay(b, "HomeRoom", "LHP1:off", 0);
    await Relay(b, "HomeRoom", "LHP1:on", 0);
    await b.Ok("LEAVE", new { channel = "hOmErOoM" });
    await b.Ok("JOIN", new { channel = "HOMEROOM" });
    await Relay(a, "HomeRoom", "LH1:rejoin-default-off", 0);
    await Rejected(b, "HomeRoom", "LH2:rejoin-sender", "home_not_subscribed");

    for (int i = 0; i < 12; i++)
    {
        await Relay(b, "HomeRoom", "LHP1:on", 0);
        var sending = a.Ok("MSG", new { channel = "HomeRoom", text = "LHMH1:racing" });
        var leaving = b.Ok("LEAVE", new { channel = "HomeRoom" });
        await Task.WhenAll(sending, leaving);
        Check((await sending).GetProperty("delivered").GetInt32() is 0 or 1, "concurrent leave delivered bounded");
        foreach (var p in peers) { await p.Barrier(); p.Messages.Clear(); }
        await b.Ok("JOIN", new { channel = "HomeRoom" });
        await Relay(a, "HomeRoom", "LH2:race-rejoin-default-off", 0);
    }

    for (int i = 0; i < 8; i++)
    {
        await Relay(b, "HomeRoom", "LHP1:on", 0);
        var sending = a.Ok("MSG", new { channel = "HomeRoom", text = "LH2:off-racing" });
        var closing = b.Ok("MSG", new { channel = "HomeRoom", text = "LHP1:off" });
        await Task.WhenAll(sending, closing);
        int count = (await sending).GetProperty("delivered").GetInt32();
        Check(count is 0 or 1 && (await closing).GetProperty("delivered").GetInt32() == 0, "concurrent OFF delivery bounded; control not broadcast");
        foreach (var p in peers)
        {
            await p.Barrier();
            Check(p.Messages.SequenceEqual(p == b && count == 1 ? new[] { "LH2:off-racing" } : Array.Empty<string>()), "concurrent OFF actual delivery matches receipt");
            p.Messages.Clear();
        }
        await Relay(a, "HomeRoom", "LHM1:after-off-ack", 0);
        await Relay(b, "HomeRoom", "LHP1:on", 0);
        await Relay(a, "HomeRoom", "LH2:rapid-reopen", 1, b);
    }

    await Relay(d, "OtherRoom", "LHP1:on", 0);
    d.Dispose();
    // Same nickname can only be reclaimed after the previous session's cleanup.
    Peer? replacement = null;
    var reconnectClock = Stopwatch.StartNew();
    while (replacement is null)
    {
        try { replacement = await Peer.Connect(port, "Other"); }
        catch (Exception) when (reconnectClock.Elapsed.TotalSeconds < 10) { await Task.Delay(20); }
    }
    using var reconnected = replacement;
    peers[3] = reconnected;
    await reconnected.Ok("JOIN", new { channel = "OtherRoom" });
    await Relay(a, "OtherRoom", "LH2:reconnect-default-off", 0);
    await Rejected(reconnected, "OtherRoom", "LHM1:reconnected-sender", "home_not_subscribed");
    await Relay(reconnected, "OTHERROOM", "LHP1:on", 0);
    await Relay(a, "otherroom", "LHMH1:reconnected-on", 1, reconnected);
    await Relay(a, "HomeRoom", "final ordinary chat", 2, b, c);
}
finally
{
    if (!server.HasExited) { server.Kill(true); await server.WaitForExitAsync(); }
}
Console.WriteLine($"HOME RELAY: {checks} checks passed");

sealed class Peer : IDisposable
{
    readonly TcpClient tcp;
    readonly StreamReader reader;
    readonly StreamWriter writer;
    long nextId;
    public string Nick { get; }
    public List<string> Messages { get; } = new();
    Peer(TcpClient tcp, string nick)
    {
        this.tcp = tcp; Nick = nick;
        reader = new(tcp.GetStream(), new UTF8Encoding(false));
        writer = new(tcp.GetStream(), new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };
    }
    public static async Task<Peer> Connect(int port, string nick)
    {
        var tcp = new TcpClient { NoDelay = true };
        await tcp.ConnectAsync(IPAddress.Loopback, port);
        var peer = new Peer(tcp, nick);
        try
        {
            if ((await peer.Read()).Command != "WELCOME") throw new Exception("Missing WELCOME");
            await peer.Ok("HELLO", new { nick });
            return peer;
        }
        catch { peer.Dispose(); throw; }
    }
    async Task<(string Command, JsonElement Body)> Read()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        string line = await reader.ReadLineAsync(timeout.Token) ?? throw new Exception("Unexpected disconnect");
        int split = line.IndexOf(' ');
        return split < 0 ? (line, default) : (line[..split], JsonDocument.Parse(line[(split + 1)..]).RootElement.Clone());
    }
    public async Task<(string Command, JsonElement Body)> Request(string command, object fields)
    {
        long id = ++nextId;
        var data = JsonSerializer.SerializeToElement(fields).EnumerateObject().ToDictionary(p => p.Name, p => (object)p.Value.Clone());
        data["id"] = id;
        await writer.WriteLineAsync(command + " " + JsonSerializer.Serialize(data));
        while (true)
        {
            var frame = await Read();
            if (frame.Command == "MSG") Messages.Add(frame.Body.GetProperty("text").GetString()!);
            if (frame.Body.ValueKind == JsonValueKind.Object && frame.Body.TryGetProperty("id", out var replyId) && replyId.GetInt64() == id) return frame;
        }
    }
    public async Task<JsonElement> Ok(string command, object fields)
    {
        var result = await Request(command, fields);
        if (result.Command != "OK") throw new Exception($"{Nick} {command}: {result.Command} {result.Body}");
        return result.Body;
    }
    public async Task Barrier()
    {
        if ((await Request("PING", new { })).Command != "PONG") throw new Exception("Missing PONG");
    }
    public void Dispose() { tcp.Dispose(); reader.Dispose(); writer.Dispose(); }
}
