using System.Runtime.CompilerServices;
using Chat.Protocol;
namespace Chat.Server;

/// <summary>Relays emoji identifiers only. Resource bytes belong to the hot-update service.</summary>
internal sealed class EmojiRelay(ServerOptions options, ChatHub hub)
{
    private readonly object _gate = new();
    // Only rate counters are retained; weak keys follow the channel lifetime without retaining rooms.
    private readonly ConditionalWeakTable<ChannelRoom, RateWindow> _windows = new();
    private sealed class RateWindow
    {
        public long Tick = Environment.TickCount64;
        public int Requests;
    }
    public bool Handle(ClientSession session, JsonValue p)
    {
        lock (_gate)
        {
            void Error(string code, string message) => session.ReplyError(p, code, message);
            if (session.Nick == null) { Error("not_registered", "Send HELLO first"); return true; }
            if (!Validation.TryChannel(p.GetString("channel"), out string channel, out string error)) { Error("bad_channel", error); return true; }
            if (!session.Channels.ContainsKey(channel) || !hub.TryGet(channel, out var room) || !room.Contains(session.Id)) { Error("not_in_channel", "Join emoji channel first"); return true; }
            if (p.GetString("action") != "send" || p.PropertyNames.Any(k => k != "id" && k != "action" && k != "channel" && k != "hash" && k != "name"))
            { Error("bad_emoji", "Only send with channel, hash and name is supported"); return true; }
            string hash = p.GetString("hash") ?? "", name = p.GetString("name") ?? "";
            if (hash.Length != 64 || hash.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
            { Error("bad_hash", "Expected lowercase SHA256 hex"); return true; }
            if (string.IsNullOrWhiteSpace(name) || name.Length > 64 || name.Any(char.IsControl))
            { Error("bad_emoji", "Name must contain 1..64 UTF-16 characters, nonblank and without controls"); return true; }
            var window = _windows.GetValue(room, _ => new RateWindow());
            long now = Environment.TickCount64;
            if (now - window.Tick >= 60000) { window.Tick = now; window.Requests = 0; }
            if (window.Requests >= 240) { Error("rate_limited", "Channel emoji minute budget exceeded"); return true; }
            string line = Wire.Serialize("EMOJIMSG", JsonValue.Object(("channel", room.Name), ("from", session.Nick), ("hash", hash), ("name", name)));
            if (TransferBudget.LineBytes(line) > options.MaxLineBytes) { Error("emoji_too_large", "Notification exceeds line limit"); return true; }
            window.Requests++;
            room.Broadcast(line, null);
            session.ReplyOk(p, ("hash", hash));
            return true;
        }
    }
}
