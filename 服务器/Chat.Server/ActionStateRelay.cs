using System.Globalization;
using Chat.Protocol;

namespace Chat.Server;

/// <summary>Ephemeral action playback metadata, partitioned by caller-supplied game scope.</summary>
internal sealed class ActionStateRelay(int maxLineBytes)
{
    public const string Command = "ACTION_STATE";

    private const long LeaseMs = 5_000;
    private const long MaxStartAgeMs = 20 * 60_000; // Covers a catalog sequence of 32 x 30s clips.
    private const long MaxStartAheadMs = 2_000;
    private const int MaxActorsPerScope = 32;
    private const int MaxActors = 1024;
    private const int ReplyEnvelopeBytes = 96;

    private sealed record Entry(long Owner, string Scope, string ActorKey, JsonValue Snapshot, int Bytes, long RenewedTick);

    private readonly object _gate = new();
    private readonly Dictionary<long, Entry> _owners = new();
    private readonly Dictionary<string, Dictionary<string, Entry>> _scopes = new(StringComparer.Ordinal);
    private long _lastSweep = Environment.TickCount64;

    public void Handle(ClientSession session, JsonValue payload)
    {
        if (!session.TryActionStateBudget())
        {
            session.ReplyError(payload, "action_rate_limited", "At most 12 action state requests per second");
            return;
        }

        string? scope = payload.GetString("scope");
        string? actor = payload.GetString("actorKey");
        JsonValue playback = payload["playback"];
        if (!ValidKey(scope) || payload.PropertyNames.Any(k => k is not ("id" or "scope" or "actorKey" or "playback")) ||
            (!payload["id"].IsUndefined && payload.GetInt64("id") is null) ||
            (playback.IsUndefined ? !payload["actorKey"].IsUndefined : !ValidActorKey(actor)))
        {
            session.ReplyError(payload, "bad_action_state", "Supply scope alone, or scope, actorKey and playback together");
            return;
        }

        long nowUtc = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        JsonValue? snapshot = null;
        if (playback.Kind is not (JsonKind.Undefined or JsonKind.Null))
        {
            string? actionId = playback.GetString("actionId");
            string? hash = playback.GetString("resourceHash");
            long? started = playback.GetInt64("startedAtUtcMs");
            if (actionId is not { Length: >= 1 and <= 32 } ||
                !actionId.All(c => c is >= 'a' and <= 'z' or >= '0' and <= '9' or '_' or '-') ||
                hash is not { Length: 64 } || !hash.All(Uri.IsHexDigit) ||
                started is null || started < nowUtc - MaxStartAgeMs || started > nowUtc + MaxStartAheadMs ||
                !ValidLeaderActorKey(playback["leaderActorKey"], actor) ||
                playback.PropertyNames.Any(k => k is not ("actionId" or "resourceHash" or "startedAtUtcMs" or "leaderActorKey")))
            {
                session.ReplyError(payload, "bad_action_state", "Invalid playback metadata");
                return;
            }
            snapshot = JsonValue.Object(("actorKey", actor!), ("playback", playback));
        }

        string? error = null;
        JsonValue[] states = [];
        lock (_gate)
        {
            long tick = Environment.TickCount64;
            if (tick - _lastSweep >= LeaseMs)
            {
                Prune(_owners.Values, tick);
                _lastSweep = tick;
            }
            else if (_scopes.TryGetValue(scope!, out var requested))
            {
                Prune(requested.Values, tick);
            }

            if (!playback.IsUndefined)
                error = Update(session.Id, scope!, actor!, snapshot, tick);
            if (error is null && _scopes.TryGetValue(scope!, out var current))
                states = current.Values.Select(entry => entry.Snapshot).ToArray();
        }

        switch (error)
        {
            case "action_actor_in_use":
                session.ReplyError(payload, error, "Another connection owns this actor's active state in this scope");
                break;
            case "action_scope_full":
                session.ReplyError(payload, error, "The action state capacity or reply size limit was reached");
                break;
            default:
                session.ReplyOk(payload, ("serverUtcMs", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()), ("states", JsonValue.Array(states)));
                break;
        }
    }

    public void Disconnect(ClientSession session)
    {
        lock (_gate)
        {
            if (_owners.TryGetValue(session.Id, out var entry)) Remove(entry);
        }
    }

    private string? Update(long owner, string scope, string actor, JsonValue? snapshot, long tick)
    {
        _scopes.TryGetValue(scope, out var entries);
        if (entries is not null && entries.TryGetValue(actor, out var claimed) && claimed.Owner != owner)
            return "action_actor_in_use";

        _owners.TryGetValue(owner, out var previous);
        if (snapshot is null)
        {
            if (previous?.Scope == scope && previous.ActorKey == actor) Remove(previous);
            return null;
        }

        int bytes = TransferBudget.LineBytes(snapshot.ToJson()); // End-of-line byte also covers the array separator.
        bool replacingInScope = previous?.Scope == scope;
        int nextCount = (entries?.Count ?? 0) + (replacingInScope ? 0 : 1);
        int nextBytes = ReplyEnvelopeBytes + bytes + (entries?.Values.Sum(entry => entry.Bytes) ?? 0) -
            (replacingInScope ? previous!.Bytes : 0);
        // A missing actor means stop. Reject overflow on write so reads are always complete.
        if (nextCount > MaxActorsPerScope || (_owners.Count >= MaxActors && previous is null) || nextBytes > maxLineBytes)
            return "action_scope_full";

        if (previous is not null) Remove(previous);
        if (!_scopes.TryGetValue(scope, out entries)) _scopes.Add(scope, entries = new(StringComparer.Ordinal));
        var entry = new Entry(owner, scope, actor, snapshot, bytes, tick);
        entries.Add(actor, entry);
        _owners.Add(owner, entry);
        return null;
    }

    private void Prune(IEnumerable<Entry> entries, long tick)
    {
        foreach (var entry in entries.Where(e => tick - e.RenewedTick >= LeaseMs).ToArray())
            Remove(entry);
    }

    private void Remove(Entry entry)
    {
        _owners.Remove(entry.Owner);
        var entries = _scopes[entry.Scope];
        entries.Remove(entry.ActorKey);
        if (entries.Count == 0) _scopes.Remove(entry.Scope);
    }

    private static bool ValidKey(string? text) => text is { Length: >= 1 and <= 128 } &&
        text.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.' or ':');

    private static bool ValidActorKey(string? text) => text is { Length: >= 1 and <= 19 } &&
        text[0] is >= '1' and <= '9' && text.All(char.IsAsciiDigit) &&
        long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _);

    private static bool ValidLeaderActorKey(JsonValue value, string? actor)
    {
        if (value.Kind is JsonKind.Undefined or JsonKind.Null) return true;
        string? leader = value.AsString();
        return leader != actor && ValidActorKey(leader);
    }
}
