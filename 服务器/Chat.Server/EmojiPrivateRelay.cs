using System.Runtime.CompilerServices;
using Chat.Protocol;

namespace Chat.Server;

/// <summary>Authenticated, point-to-point emoji routing. Never falls back to channel traffic.</summary>
internal sealed class EmojiPrivateRelay(ServerOptions options, ChatHub hub)
{
    private readonly object _gate = new();
    // Bounded by live sending connections, never by recipient names supplied by a client.
    private readonly ConditionalWeakTable<ClientSession, RateWindow> _windows = new();
    private sealed class RateWindow
    {
        public long Tick = Environment.TickCount64;
        public int Requests;
    }

    public bool Handle(ClientSession session, JsonValue payload)
    {
        lock (_gate)
        {
            void Error(string code, string message) => session.ReplyError(payload, code, message);
            if (session.Nick is null) { Error("not_registered", "Send HELLO first"); return true; }
            if (payload.PropertyNames.Any(k => k != "id" && k != "to" && k != "hash") ||
                (payload.TryGetProperty("id", out _) && !payload.GetInt64("id").HasValue))
            { Error("bad_emoji", "Only id, to and hash are supported"); return true; }
            string? rawTo = payload.GetString("to");
            if (!Validation.TryNick(rawTo, out string to, out string error) || rawTo != to)
            { Error("bad_target", "Expected an exact valid nickname: " + error); return true; }
            string hash = payload.GetString("hash") ?? "";
            if (hash.Length != 64 || hash.Any(c => !(c >= '0' && c <= '9' || c >= 'a' && c <= 'f')))
            { Error("bad_hash", "Expected lowercase SHA256 hex"); return true; }

            var window = _windows.GetValue(session, _ => new RateWindow());
            long now = Environment.TickCount64;
            if (now - window.Tick >= 60000) { window.Tick = now; window.Requests = 0; }
            if (window.Requests >= 240) { Error("rate_limited", "Private emoji minute budget exceeded"); return true; }
            // Include offline and self requests so varying target names cannot bypass the limit.
            window.Requests++;
            if (!hub.TryGetRegisteredNick(to, out var target))
            { Error("target_offline", "Target nickname is not online"); return true; }
            if (ReferenceEquals(session, target))
            { Error("self_target", "Cannot send a private emoji to yourself"); return true; }

            string line = Wire.Serialize("EMOJIPRIVATEMSG", JsonValue.Object(
                ("from", session.Nick), ("to", target.Nick!), ("hash", hash)));
            if (TransferBudget.LineBytes(line) > options.MaxLineBytes)
            { Error("emoji_too_large", "Private notification exceeds line limit"); return true; }
            // Send's bool reports whether the bounded outbound queue accepted the line.
            // A failed target queue is never retried as MSG/EMOJI or sent back to the sender.
            if (!target.Send(line))
            { Error("target_offline", "Target connection is no longer available"); return true; }
            session.ReplyOk(payload, ("hash", hash));
            return true;
        }
    }
}
