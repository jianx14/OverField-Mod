using System.Security.Cryptography;
using Chat.Protocol;

namespace Chat.Server;

internal sealed class ArcadeRelay(ServerOptions options, ChatHub hub)
{
    private readonly object _gate = new();
    // Room identity is independent of channel identity. Membership is connection scoped.
    private readonly Dictionary<string, ArcadeMatch> _matches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _membership = new(StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken token)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(250));
        try { while (await timer.WaitForNextTickAsync(token)) lock (_gate) Expire(Now()); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static JsonValue Empty(string channel, long now) => JsonValue.Object(("exists", false),
        ("channel", channel), ("phase", "idle"), ("serverNowMs", now), ("beacon", JsonValue.Null));
    private JsonValue Rooms(string channel, long now) => JsonValue.Array(_matches.Values
        .Where(m => m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase) && m.Phase != "idle")
        .OrderBy(m => m.MatchId, StringComparer.Ordinal).Select(m => m.DirectorySnapshot(now)).ToArray());
    public bool Handle(ClientSession sender, JsonValue request)
    {
        lock (_gate)
        {
            if (sender.Nick is null) return Error(sender, request, "not_handshaken");
            if (!Validation.TryChannel(request.GetString("channel"), out string channel, out _)) return Error(sender, request, "bad_channel");
            if (!sender.Channels.ContainsKey(channel)) return Error(sender, request, "not_in_channel");
            long now = Now(); Expire(now);
            string action = request.GetString("action") ?? "";
            string? requested = request.GetString("matchId");
            _membership.TryGetValue(sender.SessionId, out string? current);
            _matches.TryGetValue(requested ?? current ?? "", out ArcadeMatch? match);
            if (match != null && !match.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)) match = null;
            if (action == "snapshot")
            {
                if (requested != null && match == null) return Error(sender, request, "stale_arcade");
                sender.ReplyOk(request, ("arcade", match?.Snapshot(now) ?? Empty(channel, now)), ("rooms", Rooms(channel, now)), ("serverNowMs", now));
                return true;
            }
            if (action is not ("create" or "join" or "leave" or "start" or "fall" or "beacon")) return Error(sender, request, "bad_arcade_action");
            int headId = 0;
            if ((action is "create" or "join") && request.TryGetProperty("headId", out JsonValue head))
            {
                long? value = head.AsInt64();
                if (!value.HasValue || value.Value < 0 || value.Value > int.MaxValue) return Error(sender, request, "bad_arcade_head");
                headId = (int)value.Value;
            }
            if (action == "create")
            {
                if (current != null) return Error(sender, request, "already_in_arcade");
                match = new(channel, sender.SessionId, sender.Nick, 0, headId);
                _matches.Add(match.MatchId, match);
                if (!Fits(match, now)) { _matches.Remove(match.MatchId); return Error(sender, request, "arcade_too_large"); }
                _membership.Add(sender.SessionId, match.MatchId);
            }
            else
            {
                // Never guess among multiple beacons; an old/missing target cannot mutate a room.
                if (requested == null) return Error(sender, request, "match_id_required");
                if (match == null) return Error(sender, request, "stale_arcade");
                if (action == "join" && current != null && current != match.MatchId) return Error(sender, request, "already_in_arcade");
                if (action != "join" && current != match.MatchId) return Error(sender, request, "not_arcade_player");
                string? error = null;
                switch (action)
                {
                    case "join":
                        if (current == null && match.Phase != "lobby") return Error(sender, request, "arcade_not_lobby");
                        if (!match.Players.Any(p => p.Id == sender.SessionId))
                        {
                            if (match.Players.Count >= ArcadeProtocol.MaxPlayers) return Error(sender, request, "arcade_full");
                            match.Players.Add(new(sender.SessionId, sender.Nick, 0, headId));
                            bool fits = Fits(match, now);
                            match.Players.RemoveAt(match.Players.Count - 1);
                            if (!fits) return Error(sender, request, "arcade_too_large");
                        }
                        error = match.Join(sender.SessionId, sender.Nick, 0, headId);
                        if (error == null) _membership[sender.SessionId] = match.MatchId;
                        break;
                    case "beacon":
                        request.TryGetProperty("beacon", out JsonValue beacon);
                        error = match.SetBeacon(sender.SessionId, beacon, () => Fits(match, now)); break;
                    case "start": error = match.Start(sender.SessionId, now, RandomNumberGenerator.GetInt32(1, int.MaxValue)); break;
                    case "fall":
                        if (request.TryGetProperty("playerId", out _) || request.TryGetProperty("targetId", out _)) return Error(sender, request, "bad_arcade_target");
                        error = match.Fall(sender.SessionId, now); break;
                    case "leave":
                        match.Leave(sender.SessionId, now, "left");
                        _membership.Remove(sender.SessionId); break;
                }
                if (error is not null) return Error(sender, request, error);
            }
            if (match.Phase == "idle") Remove(match);
            sender.ReplyOk(request, ("arcade", action == "leave" ? Empty(channel, now) : match.Snapshot(now)), ("rooms", Rooms(channel, now)), ("serverNowMs", now));
            Notify(match, match.Phase == "podium" ? "finished" : action, now);
            return true;
        }
    }
    public void Leave(ClientSession sender, string channel, string reason)
    {
        lock (_gate)
        {
            if (!_membership.TryGetValue(sender.SessionId, out string? id) || !_matches.TryGetValue(id, out ArcadeMatch? match)
                || !match.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)) return;
            _membership.Remove(sender.SessionId);
            long now = Now();
            if (match.Leave(sender.SessionId, now, reason))
            {
                if (match.Phase == "idle") Remove(match);
                Notify(match, match.Phase == "podium" ? "finished" : "leave", now);
            }
        }
    }
    private void Remove(ArcadeMatch match)
    {
        _matches.Remove(match.MatchId);
        foreach (string member in _membership.Where(p => p.Value == match.MatchId).Select(p => p.Key).ToArray()) _membership.Remove(member);
    }
    private void Expire(long now)
    {
        foreach (ArcadeMatch running in _matches.Values.ToArray())
            if (running.Tick(now)) Notify(running, "finished", now);
        foreach (ArcadeMatch match in _matches.Values.Where(m => m.Phase == "podium" && now >= m.PodiumUntilMs).ToArray())
        {
            Remove(match);
            Notify(match, "released", now);
        }
    }
    private JsonValue Event(ArcadeMatch match, string type, long now) => JsonValue.Object(("type", type),
        ("arcade", type == "released" ? JsonValue.Object(("exists", false), ("channel", match.Channel),
            ("matchId", match.MatchId), ("phase", "idle"), ("version", match.Version + 1),
            ("serverNowMs", now), ("beacon", JsonValue.Null)) : match.Snapshot(now)), ("rooms", Rooms(match.Channel, now)), ("serverNowMs", now));
    // Include the complete directory in preflight. Reserve room for later ranking growth.
    private bool Fits(ArcadeMatch match, long now) => _matches.Values
        .Where(m => m.Channel.Equals(match.Channel, StringComparison.OrdinalIgnoreCase))
        .All(m => (long)TransferBudget.LineBytes(Wire.Serialize(ArcadeProtocol.Event,
            Event(m, "finished", now))) * 2 + 512 <= options.MaxLineBytes);
    private void Notify(ArcadeMatch match, string type, long now)
    {
        if (hub.TryGet(match.Channel, out ChannelRoom room)) room.Broadcast(Wire.Serialize(ArcadeProtocol.Event,
            Event(match, type, now)), null);
    }
    private static bool Error(ClientSession sender, JsonValue request, string code)
    { sender.ReplyError(request, code, code); return true; }
}
