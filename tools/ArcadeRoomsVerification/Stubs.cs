using Chat.Protocol;
namespace Chat.Server;
// Narrow adapters retain requests/events so the real relay can be exercised offline.
internal sealed class ServerOptions { public int MaxLineBytes { get; set; } = 100000; }
internal sealed class ClientSession(string id, string? nick)
{
    public string SessionId { get; } = id;
    public string? Nick { get; } = nick;
    public CancellationToken SessionToken => CancellationToken.None;
    public bool Send(string line) => true;
    public Dictionary<string, bool> Channels { get; } = new(StringComparer.OrdinalIgnoreCase);
    public JsonValue Reply { get; private set; } = JsonValue.Null;
    public string? Error { get; private set; }
    public void ReplyOk(JsonValue request, params (string, JsonValue)[] fields) { Reply = JsonValue.Object(fields); Error = null; }
    public void ReplyError(JsonValue request, string code, string message) { Error = code; }
}
internal sealed class ChannelRoom { public List<string> Lines { get; } = []; public int Broadcast(string line, long? except) { Lines.Add(line); return 1; } }
internal sealed class ChatHub
{
    public Dictionary<string, ChannelRoom> Rooms { get; } = new(StringComparer.OrdinalIgnoreCase);
    public bool TryGet(string name, out ChannelRoom room) => Rooms.TryGetValue(name, out room!);
}
internal static class Validation
{
    public static bool TryChannel(string? value, out string channel, out string error) { channel = value ?? ""; error = ""; return channel.Length > 0; }
}
internal static class TransferBudget { public static int LineBytes(string line) => System.Text.Encoding.UTF8.GetByteCount(line) + 1; }
