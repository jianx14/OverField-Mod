using Chat.Protocol;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace EmojiModule;

// Dedicated point-to-point command. Private traffic must never fall back to public MSG/EMOJI.
internal sealed class EmojiPrivateTransport
{
    public const string Command = "EMOJIPRIVATE";
    public const string Notification = "EMOJIPRIVATEMSG";
    private readonly Func<string, string, CancellationToken, Task<string>> _request;
    public EmojiPrivateTransport(Func<string, string, CancellationToken, Task<string>> request) => _request = request;

    public async Task SendAsync(string peerNick, string hash, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!ValidNick(peerNick)) throw new ArgumentException("无法确认私聊对象的 mod 昵称", nameof(peerNick));
        if (!EmojiStore.ValidHash(hash)) throw new ArgumentException("Expected canonical SHA256", nameof(hash));
        var fields = new JObject { ["to"] = peerNick, ["hash"] = hash };
        try { await _request(Command, fields.ToString(Formatting.None), token).ConfigureAwait(false); }
        catch (ChatException e) when (e.Code == "unknown_command")
        { throw new InvalidOperationException("服务器尚不支持表情私聊，请更新聊天服务器", e); }
    }

    public static bool TryReceive(string command, string json, string? localNick, out EmojiEnvelope? message)
    {
        message = null;
        if (command != Notification || json == null || json.Length > 2048 || !ValidNick(localNick)) return false;
        try
        {
            var fields = JObject.Parse(json, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
            if (fields["from"]?.Type != JTokenType.String || fields["to"]?.Type != JTokenType.String || fields["hash"]?.Type != JTokenType.String) return false;
            string from = (string)fields["from"]!, to = (string)fields["to"]!, hash = (string)fields["hash"]!;
            if (!ValidNick(from) || !EmojiStore.ValidHash(hash) || !string.Equals(to, localNick, StringComparison.OrdinalIgnoreCase)) return false;
            message = new EmojiEnvelope("", from, hash, "自定义表情", EmojiScope.Private);
            return true;
        }
        catch (JsonException) { return false; }
    }
    private static bool ValidNick(string? nick) => !string.IsNullOrWhiteSpace(nick) && nick.Length <= 32
        && !nick.Any(c => char.IsControl(c) || char.IsWhiteSpace(c));
}
