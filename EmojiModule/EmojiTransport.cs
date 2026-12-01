using Chat.Protocol;

namespace EmojiModule;

internal enum EmojiScope { Nearby, World, Private }

internal sealed record EmojiDestination(EmojiScope Scope, long PeerId, string PeerNick);
internal sealed record EmojiEnvelope(string Channel, string From, string Hash, string Name,
    EmojiScope Scope = EmojiScope.Nearby, long PeerId = 0);

// Per-connection capability state. Only an explicit command rejection permits a retry.
internal sealed class EmojiTransport
{
    private const string Prefix = "[mod-emoji:v1:]";
    private const string NearbyPrefix = "[mod-emoji:v2:n:]";
    private const string WorldPrefix = "[mod-emoji:v2:w:]";
    private readonly Func<string, string, string, CancellationToken, Task> _native;
    private readonly Func<string, string, CancellationToken, Task<int>> _text;
    public bool Legacy { get; private set; }

    public EmojiTransport(Func<string, string, string, CancellationToken, Task> native,
        Func<string, string, CancellationToken, Task<int>> text)
    { _native = native; _text = text; }

    // The original entry point preserves v1 MSG and the original native image name.
    public Task<bool> SendAsync(string channel, string hash, string name, CancellationToken token)
        => SendCoreAsync(channel, hash, name, token, null);

    // Scope travels in the native name so existing hosts need no protocol upgrade.
    public Task<bool> SendAsync(string channel, string hash, string name, CancellationToken token, EmojiScope scope)
        => SendCoreAsync(channel, hash, name, token, scope);

    // Returns true only when MSG succeeded and the caller must supply the sender's local echo.
    private async Task<bool> SendCoreAsync(string channel, string hash, string name, CancellationToken token, EmojiScope? scope)
    {
        token.ThrowIfCancellationRequested();
        string encoded = scope.HasValue ? Encode(hash, scope.Value) : Encode(hash);
        string nativeName = scope.HasValue ? ScopePrefix(scope.Value) : name;
        if (!Legacy)
        {
            try { await _native(channel, hash, nativeName, token).ConfigureAwait(false); return false; }
            catch (ChatException e) when (e.Code == "unknown_command") { Legacy = true; }
        }
        token.ThrowIfCancellationRequested();
        await _text(channel, encoded, token).ConfigureAwait(false);
        return true;
    }

    private static string ScopePrefix(EmojiScope scope) => scope switch
    {
        EmojiScope.Nearby => NearbyPrefix,
        EmojiScope.World => WorldPrefix,
        _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "Unknown emoji scope")
    };

    public static string Encode(string hash) => EmojiStore.ValidHash(hash)
        ? Prefix + hash : throw new ArgumentException("Expected canonical SHA256", nameof(hash));

    public static string Encode(string hash, EmojiScope scope) => EmojiStore.ValidHash(hash)
        ? ScopePrefix(scope) + hash : throw new ArgumentException("Expected canonical SHA256", nameof(hash));

    public static bool TryDecodeNativeScope(string? name, out EmojiScope scope)
    {
        scope = EmojiScope.Nearby;
        if (name == NearbyPrefix) return true;
        if (name != WorldPrefix) return false;
        scope = EmojiScope.World;
        return true;
    }

    public static bool TryDecode(string? text, out string hash) => TryDecode(text, out hash, out _);

    public static bool TryDecode(string? text, out string hash, out EmojiScope scope)
    {
        hash = "";
        scope = EmojiScope.Nearby;
        if (text == null) return false;
        string prefix;
        EmojiScope candidateScope;
        if (text.StartsWith(Prefix, StringComparison.Ordinal))
        { prefix = Prefix; candidateScope = EmojiScope.Nearby; }
        else if (text.StartsWith(NearbyPrefix, StringComparison.Ordinal))
        { prefix = NearbyPrefix; candidateScope = EmojiScope.Nearby; }
        else if (text.StartsWith(WorldPrefix, StringComparison.Ordinal))
        { prefix = WorldPrefix; candidateScope = EmojiScope.World; }
        else return false;
        if (text.Length != prefix.Length + 64) return false;
        string candidate = text[prefix.Length..];
        if (!EmojiStore.ValidHash(candidate)) return false;
        hash = candidate;
        scope = candidateScope;
        return true;
    }
}
