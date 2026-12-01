using System.Net;
using System.Net.Sockets;
using System.Text;
using Chat.Protocol;
using Chat.Server;

internal static class Program
{
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
    private static int _checks;
    public static async Task<int> Main()
    {
        try
        {
            await WithServer(Wire.DefaultLineBytes, VerifyRouting);
            await WithServer(256, VerifyLineBudget);
            Console.WriteLine($"EMOJI PRIVATE PASS: {_checks} checks (real TCP, production dispatcher/relay)");
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
    private static async Task WithServer(int maxLine, Func<int, Task> verify)
    {
        var reservation = new TcpListener(IPAddress.Loopback, 0);
        reservation.Start();
        int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
        reservation.Stop();
        using var stop = new CancellationTokenSource();
        Task server = new ChatTcpServer(new ServerOptions {
            Host = "127.0.0.1", Port = port, HeartbeatSeconds = 0,
            DefaultChannel = "", MaxLineBytes = maxLine
        }, new ChatHub()).RunAsync(stop.Token);
        try { await verify(port).WaitAsync(TimeSpan.FromSeconds(45)); }
        finally { await stop.CancelAsync(); await server.WaitAsync(TimeSpan.FromSeconds(5)); }
    }
    private static async Task VerifyRouting(int port)
    {
        using var sender = await Peer.Connect(port, "Alice");
        using var target = await Peer.Connect(port, "Bob");
        using var observer = await Peer.Connect(port);
        await Error(observer, "not_registered", ("to", "Bob"), ("hash", Hash));
        Check((await observer.Request("HELLO", ("nick", "Watcher"))).Command == "OK", "third client registers after unauthenticated private request was rejected");
        await sender.Request("JOIN", ("channel", "alpha"));
        await target.Request("JOIN", ("channel", "beta"));
        await observer.Request("JOIN", ("channel", "alpha"));
        await sender.Drain(); await target.Drain(); await observer.Drain();

        Packet ack = await sender.Request("EMOJIPRIVATE", ("to", "bOb"), ("hash", Hash));
        Check(ack.Command == "OK" && ack.Payload.GetString("hash") == Hash, "cross-channel private request acknowledges hash");
        Packet[] received = await target.Drain();
        Packet[] privatePackets = received.Where(IsPrivate).ToArray();
        Check(privatePackets.Length == 1, "only exact target receives one private notification");
        Packet delivery = privatePackets.Single();
        Check(delivery.Payload.GetString("from") == "Alice" && delivery.Payload.GetString("to") == "Bob" && delivery.Payload.GetString("hash") == Hash,
            "from uses authenticated sender, case-insensitive lookup returns authenticated target spelling");
        Check(delivery.Payload.PropertyNames.Order().SequenceEqual(new[] { "from", "hash", "to" }), "notification contains exactly from/to/hash, no channel/id/name");
        Check(!(await sender.Drain()).Any(IsAnyMessage), "sender receives ACK only, without private echo or public fallback");
        Check(!(await observer.Drain()).Any(IsAnyMessage), "same-channel bystander sees no private or public fallback");

        foreach (string field in new[] { "from", "channel", "name", "action", "unexpected" })
            await Error(sender, "bad_emoji", ("to", "Bob"), ("hash", Hash), (field, "forged"));
        foreach (string badHash in new[] { "", Hash[..63], Hash + "0", Hash.ToUpperInvariant(), new string('g', 64), "../" + Hash })
            await Error(sender, "bad_hash", ("to", "Bob"), ("hash", badHash));
        foreach (string badTo in new[] { "", " ", " Bob", "Bob ", "Bob Smith", new string('x', 33), "Bob\n" })
            await Error(sender, "bad_target", ("to", badTo), ("hash", Hash));
        await Error(sender, "bad_target", ("to", 123), ("hash", Hash));
        await Error(sender, "bad_hash", ("to", "Bob"));
        await Error(sender, "self_target", ("to", "ALICE"), ("hash", Hash));
        await Error(sender, "target_offline", ("to", "absent"), ("hash", Hash));
        await Error(sender, "target_offline", ("to", "Bo"), ("hash", Hash));
        Check(!(await target.Drain()).Any(IsAnyMessage) && !(await observer.Drain()).Any(IsAnyMessage), "forgery, malformed fields and offline requests never route any message");

        await sender.Request("LEAVE", ("channel", "alpha"));
        await target.Request("LEAVE", ("channel", "beta"));
        await sender.Drain(); await target.Drain(); await observer.Drain();
        Check((await sender.Request("EMOJIPRIVATE", ("to", "Bob"), ("hash", Hash))).Command == "OK", "registered peers with zero joined channels can exchange private emoji");
        Check((await target.Drain()).Count(IsPrivate) == 1, "zero-channel target receives exactly one notification");
        Check(!(await observer.Drain()).Any(IsAnyMessage) && !(await sender.Drain()).Any(IsAnyMessage), "zero-channel route still never leaks or echoes");

        int offline = 0;
        while (offline <= 240)
        {
            Packet reply = await sender.Request("EMOJIPRIVATE", ("to", "missing-" + offline), ("hash", Hash));
            if (reply.Payload.GetString("code") == "rate_limited") break;
            if (reply.Command != "ERR" || reply.Payload.GetString("code") != "target_offline") throw new InvalidOperationException("Unexpected budget response");
            offline++;
        }
        Check(offline > 0 && offline < 240, "distinct offline target names share the sender's fixed 240/min connection budget");
        await Error(sender, "rate_limited", ("to", "Bob"), ("hash", Hash));
        Check((await observer.Request("EMOJIPRIVATE", ("to", "Bob"), ("hash", Hash))).Command == "OK", "another sending connection has an independent private budget");
        privatePackets = (await target.Drain()).Where(IsPrivate).ToArray();
        Check(privatePackets.Length == 1 && privatePackets[0].Payload.GetString("from") == "Watcher", "rate-limited sender cannot deliver; independent connection alone delivers");
        Check(!(await sender.Drain()).Any(IsAnyMessage) && !(await observer.Drain()).Any(IsAnyMessage), "rate-limit failures never become public messages or sender echoes");

        // Await QUIT and server shutdown of this socket before asking another client to route to it.
        Packet quit = await target.RequestQuit();
        Check(quit.Command == "BYE", "target disconnect completes the authenticated session");
        await Error(observer, "target_offline", ("to", "Bob"), ("hash", Hash));
    }
    private static async Task VerifyLineBudget(int port)
    {
        using var sender = await Peer.Connect(port, new string('发', 32));
        using var target = await Peer.Connect(port, new string('收', 32));
        using var observer = await Peer.Connect(port, "Watcher");
        await sender.Drain(); await target.Drain(); await observer.Drain();
        await Error(sender, "emoji_too_large", ("to", new string('收', 32)), ("hash", Hash));
        Check(!(await target.Drain()).Any(IsAnyMessage) && !(await observer.Drain()).Any(IsAnyMessage), "serialized notification exceeding line budget is rejected before target enqueue");
    }
    private static bool IsPrivate(Packet p) => p.Command == "EMOJIPRIVATEMSG";
    private static bool IsAnyMessage(Packet p) => p.Command is "EMOJIPRIVATEMSG" or "EMOJIMSG" or "MSG" or "PRIVMSG";
    private static async Task Error(Peer peer, string code, params (string, JsonValue)[] fields)
    {
        Packet result = await peer.Request("EMOJIPRIVATE", fields);
        Check(result.Command == "ERR" && result.Payload.GetString("code") == code, "private error: " + code);
    }
    private static void Check(bool ok, string label)
    {
        if (!ok) throw new InvalidOperationException("FAIL: " + label);
        _checks++; Console.WriteLine("PASS: " + label);
    }
    private sealed record Packet(string Command, JsonValue Payload);
    private sealed class Peer(TcpClient tcp) : IDisposable
    {
        private readonly NetworkStream _stream = tcp.GetStream();
        private readonly LineReader _reader = new(tcp.GetStream());
        private readonly List<Packet> _received = [];
        private long _sequence;
        public static async Task<Peer> Connect(int port, string? nick = null)
        {
            var tcp = new TcpClient { NoDelay = true };
            await tcp.ConnectAsync(IPAddress.Loopback, port);
            var peer = new Peer(tcp);
            if (nick != null && (await peer.Request("HELLO", ("nick", nick))).Command != "OK") throw new IOException("HELLO failed");
            return peer;
        }
        public async Task<Packet> Request(string command, params (string, JsonValue)[] fields)
        {
            long id = ++_sequence;
            var values = new List<(string, JsonValue)> { ("id", id) }; values.AddRange(fields);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _stream.WriteAsync(Encoding.UTF8.GetBytes(Wire.Serialize(command, JsonValue.Object(values.ToArray())) + "\n"), timeout.Token);
            while (true)
            {
                string? line = await _reader.ReadLineAsync(timeout.Token);
                if (line == null) throw new IOException("Peer closed before response");
                if (!Wire.TryParse(line, out string op, out JsonValue payload, out string error)) throw new IOException(error);
                var packet = new Packet(op, payload);
                if ((op is "OK" or "ERR" or "PONG") && payload.GetInt64("id") == id) return packet;
                _received.Add(packet);
            }
        }
        public async Task<Packet[]> Drain()
        {
            // TCP PING/PONG queue barrier proves absence without arbitrary negative-assertion sleeps.
            await Request("PING"); var packets = _received.ToArray(); _received.Clear(); return packets;
        }
        public async Task<Packet> RequestQuit()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await _stream.WriteAsync(Encoding.UTF8.GetBytes("QUIT {}\n"), timeout.Token);
            Packet? bye = null;
            while (await _reader.ReadLineAsync(timeout.Token) is { } line)
                if (Wire.TryParse(line, out string op, out JsonValue data, out _) && op == "BYE") bye = new Packet(op, data);
            return bye ?? throw new IOException("No BYE");
        }
        public void Dispose() => tcp.Dispose();
    }
}
