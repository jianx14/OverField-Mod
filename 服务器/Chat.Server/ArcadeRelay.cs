using System.Security.Cryptography;
using Chat.Protocol;

namespace Chat.Server;

internal sealed class ArcadeRelay(ServerOptions options, ChatHub hub)
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ArcadeMatch> _matches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, DoudizhuMatch> _ddzMatches = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _membership = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ClientSession> _sessions = new(StringComparer.Ordinal);

    public async Task RunAsync(CancellationToken token)
    {
        using PeriodicTimer timer = new(TimeSpan.FromMilliseconds(250));
        try { while (await timer.WaitForNextTickAsync(token)) lock (_gate) Expire(Now()); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
    }
    private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private static JsonValue Empty(string channel, long now) => JsonValue.Object(("exists", false), ("channel", channel), ("gameType", "blocks"), ("maxPlayers", ArcadeProtocol.MaxPlayers), ("phase", "idle"), ("serverNowMs", now), ("beacon", JsonValue.Null));

    private JsonValue Rooms(string channel, long now, bool includeDdz = true) => JsonValue.Array(
        _matches.Values.Where(m => m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase) && m.Phase != "idle").Select(m => m.DirectorySnapshot(now))
        .Concat(_ddzMatches.Values.Where(m => includeDdz && m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase) && m.Phase == "lobby").Select(m => m.DirectorySnapshot(now)))
        .OrderBy(m => m.GetString("matchId"), StringComparer.Ordinal).ToArray());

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
            _matches.TryGetValue(requested ?? current ?? "", out ArcadeMatch? block);
            _ddzMatches.TryGetValue(requested ?? current ?? "", out DoudizhuMatch? ddz);
            if (block != null && !block.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)) block = null;
            if (ddz != null && !ddz.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase)) ddz = null;
            long? beans = null;
            if ((ddz != null || action == "create" && request.GetString("gameType") == "doudizhu") && request.TryGetProperty("beanBalance", out JsonValue balance))
            {
                beans = balance.AsInt64();
                if (!beans.HasValue || beans.Value < 0) return Error(sender, request, "bad_doudizhu_wallet");
            }

            if (action == "snapshot")
            {
                if (requested != null && block == null && ddz == null) return Error(sender, request, "stale_arcade");
                if (ddz != null)
                {
                    bool member = current == ddz.MatchId;
                    if (requested != null && !member && ddz.Phase != "lobby") return Error(sender, request, "doudizhu_forbidden");
                    if (member && beans.HasValue && ddz.UpdateBeans(sender.SessionId, beans.Value)) NotifyDdz(ddz, "snapshot", now);
                    sender.ReplyOk(request, ("arcade", member ? ddz.Snapshot(now, sender.SessionId) : ddz.Snapshot(now, null, true)), ("rooms", Rooms(channel, now)), ("serverNowMs", now));
                }
                else sender.ReplyOk(request, ("arcade", block?.Snapshot(now) ?? Empty(channel, now)), ("rooms", Rooms(channel, now)), ("serverNowMs", now));
                return true;
            }
            if (action is not ("create" or "join" or "leave" or "start" or "fall" or "beacon" or "bid" or "play" or "pass")) return Error(sender, request, "bad_arcade_action");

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
                block = null; ddz = null;
                if (request.TryGetProperty("gameType", out JsonValue game) && game.Kind != JsonKind.String) return Error(sender, request, "bad_game_type");
                string gameType = request.GetString("gameType") ?? "blocks";
                if (gameType == "doudizhu")
                {
                    ddz = new(channel, sender.SessionId, sender.Nick, headId, beans); _ddzMatches.Add(ddz.MatchId, ddz);
                    if (!FitsDdz(ddz, now)) { _ddzMatches.Remove(ddz.MatchId); return Error(sender, request, "arcade_too_large"); }
                    _membership.Add(sender.SessionId, ddz.MatchId);
                }
                else if (gameType == "blocks")
                {
                    block = new(channel, sender.SessionId, sender.Nick, 0, headId); _matches.Add(block.MatchId, block);
                    if (!Fits(block, now)) { _matches.Remove(block.MatchId); return Error(sender, request, "arcade_too_large"); }
                    _membership.Add(sender.SessionId, block.MatchId);
                }
                else return Error(sender, request, "bad_game_type");
            }
            else
            {
                if (requested == null) return Error(sender, request, "match_id_required");
                if (block == null && ddz == null) return Error(sender, request, "stale_arcade");
                if (action == "join" && current != null && current != requested) return Error(sender, request, "already_in_arcade");
                if (action != "join" && current != requested) return Error(sender, request, "not_arcade_player");
                string? error;
                if (ddz != null)
                {
                    if (current == ddz.MatchId && beans.HasValue) ddz.UpdateBeans(sender.SessionId, beans.Value);
                    error = action switch
                    {
                        "join" => JoinDdz(ddz, sender, headId, current, now, beans),
                        "beacon" => SetDdzBeacon(ddz, sender, request, now),
                        "start" => ddz.Start(sender.SessionId, now, RandomNumberGenerator.GetInt32(1, int.MaxValue)),
                        "bid" => RequestBid(ddz, sender, request, now),
                        "play" => RequestPlay(ddz, sender, request, now),
                        "pass" => ddz.Pass(sender.SessionId, now),
                        "leave" => LeaveDdz(ddz, sender.SessionId, now, "left"),
                        _ => "bad_doudizhu_action"
                    };
                    if (error == null && action == "join") _membership[sender.SessionId] = ddz.MatchId;
                }
                else
                {
                    if (action == "fall" && (request.TryGetProperty("playerId", out _) || request.TryGetProperty("targetId", out _))) return Error(sender, request, "bad_arcade_target");
                    error = action switch
                    {
                        "join" => JoinBlocks(block!, sender, headId, current, now),
                        "beacon" => SetBeacon(block!, sender, request, now),
                        "start" => block!.Start(sender.SessionId, now, RandomNumberGenerator.GetInt32(1, int.MaxValue)),
                        "fall" => block!.Fall(sender.SessionId, now),
                        "leave" => LeaveBlocks(block!, sender.SessionId, now),
                        _ => "bad_arcade_action"
                    };
                    if (error == null && action == "join") _membership[sender.SessionId] = block!.MatchId;
                }
                if (error is not null) return Error(sender, request, error);
            }

            bool isDdz = ddz != null;
            string id = isDdz ? ddz!.MatchId : block!.MatchId;
            if ((isDdz && ddz!.Phase == "idle") || (!isDdz && block!.Phase == "idle")) Remove(id, isDdz);
            if (action is "create" or "join") _sessions[sender.SessionId] = sender;
            JsonValue selected = action == "leave" ? Empty(channel, now) : isDdz ? ddz!.Snapshot(now, sender.SessionId) : block!.Snapshot(now);
            sender.ReplyOk(request, ("arcade", selected), ("rooms", Rooms(channel, now)), ("serverNowMs", now));
            if (isDdz) NotifyDdz(ddz!, ddz!.Phase is "finished" or "cancelled" ? ddz.Phase : action, now); else NotifyBlocks(block!, block!.Phase == "podium" ? "finished" : action, now);
            return true;
        }
    }

    private static string? RequestBid(DoudizhuMatch match, ClientSession sender, JsonValue request, long now)
    { long? value = request.GetInt64("value"); return value.HasValue && value.Value is >= 0 and <= 3 ? match.Bid(sender.SessionId, (int)value.Value, now) : "bad_bid"; }
    private static string? RequestPlay(DoudizhuMatch match, ClientSession sender, JsonValue request, long now)
    {
        if (!request.TryGetProperty("cards", out JsonValue cards) || cards.Kind != JsonKind.Array || cards.Items.Count is < 1 or > 20) return "bad_cards";
        List<int> values = []; foreach (JsonValue c in cards.Items) { long? v = c.AsInt64(); if (!v.HasValue || v.Value is < 0 or > 53) return "bad_cards"; values.Add((int)v.Value); }
        return match.Play(sender.SessionId, values, now);
    }
    private string? SetBeacon(ArcadeMatch match, ClientSession sender, JsonValue request, long now)
    { request.TryGetProperty("beacon", out JsonValue beacon); return match.SetBeacon(sender.SessionId, beacon, () => Fits(match, now)); }
    private string? SetDdzBeacon(DoudizhuMatch match, ClientSession sender, JsonValue request, long now)
    { request.TryGetProperty("beacon", out JsonValue beacon); return match.SetBeacon(sender.SessionId, beacon, () => FitsDdz(match, now)); }
    private string? JoinBlocks(ArcadeMatch match, ClientSession sender, int headId, string? current, long now)
    {
        if (current == null && match.Phase != "lobby") return "arcade_not_lobby";
        if (!match.Players.Any(p => p.Id == sender.SessionId))
        {
            if (match.Players.Count >= match.MaxPlayers) return "arcade_full";
            match.Players.Add(new(sender.SessionId, sender.Nick!, 0, headId)); bool fits = Fits(match, now); match.Players.RemoveAt(match.Players.Count - 1);
            if (!fits) return "arcade_too_large";
        }
        return match.Join(sender.SessionId, sender.Nick!, 0, headId);
    }
    private string? JoinDdz(DoudizhuMatch match, ClientSession sender, int headId, string? current, long now, long? beans = null)
    {
        if (current == match.MatchId) return null;
        if (match.Phase != "lobby") return "arcade_not_lobby";
        if (match.Players.Count >= match.MaxPlayers) return "doudizhu_full";
        match.Players.Add(new(sender.SessionId, sender.Nick!, headId, beans)); bool fits = FitsDdz(match, now); match.Players.RemoveAt(match.Players.Count - 1);
        return fits ? match.Join(sender.SessionId, sender.Nick!, headId, beans) : "arcade_too_large";
    }
    private string? LeaveBlocks(ArcadeMatch match, string id, long now)
    { match.Leave(id, now, "left"); _membership.Remove(id); _sessions.Remove(id); return null; }
    private string? LeaveDdz(DoudizhuMatch match, string id, long now, string reason)
    { match.Leave(id, now, reason); _membership.Remove(id); _sessions.Remove(id); return null; }

    public void Leave(ClientSession sender, string channel, string reason)
    {
        lock (_gate)
        {
            if (!_membership.TryGetValue(sender.SessionId, out string? id)) return;
            if (_ddzMatches.TryGetValue(id, out DoudizhuMatch? ddz) && ddz.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase))
            { _membership.Remove(sender.SessionId); _sessions.Remove(sender.SessionId); ddz.Leave(sender.SessionId, Now(), reason); if (ddz.Phase == "idle") Remove(id, true); NotifyDdz(ddz, ddz.Phase, Now()); return; }
            if (_matches.TryGetValue(id, out ArcadeMatch? block) && block.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase))
            { _membership.Remove(sender.SessionId); _sessions.Remove(sender.SessionId); if (block.Leave(sender.SessionId, Now(), reason)) { if (block.Phase == "idle") Remove(id, false); NotifyBlocks(block, block.Phase == "podium" ? "finished" : "leave", Now()); } }
        }
    }

    private void Remove(string id, bool ddz)
    {
        if (ddz) _ddzMatches.Remove(id); else _matches.Remove(id);
        foreach (string member in _membership.Where(p => p.Value == id).Select(p => p.Key).ToArray()) { _membership.Remove(member); _sessions.Remove(member); }
    }
    private void Expire(long now)
    {
        foreach (ArcadeMatch running in _matches.Values.ToArray()) if (running.Tick(now)) NotifyBlocks(running, "finished", now);
        foreach (DoudizhuMatch running in _ddzMatches.Values.ToArray()) if (running.Tick(now)) NotifyDdz(running, running.Phase, now);
        foreach (DoudizhuMatch match in _ddzMatches.Values.Where(m => m.Phase is "finished" or "cancelled" && now >= m.FinishedUntilMs).ToArray()) { NotifyDdz(match, "released", now); Remove(match.MatchId, true); }
        foreach (ArcadeMatch match in _matches.Values.Where(m => m.Phase == "podium" && now >= m.PodiumUntilMs).ToArray()) { Remove(match.MatchId, false); NotifyBlocks(match, "released", now); }
    }
    private static JsonValue Released(string channel, string id, string gameType, int maxPlayers, long version, long now) => JsonValue.Object(("exists", false), ("channel", channel), ("matchId", id), ("gameType", gameType), ("maxPlayers", maxPlayers), ("phase", "idle"), ("version", version + 1), ("serverNowMs", now), ("beacon", JsonValue.Null));
    private JsonValue BlockEvent(ArcadeMatch match, string type, long now) => JsonValue.Object(("type", type), ("arcade", type == "released" ? Released(match.Channel, match.MatchId, "blocks", match.MaxPlayers, match.Version, now) : match.Snapshot(now)), ("rooms", Rooms(match.Channel, now, false)), ("serverNowMs", now));
    private JsonValue DdzEvent(DoudizhuMatch match, string type, string viewer, long now) => JsonValue.Object(("type", type), ("arcade", type == "released" ? Released(match.Channel, match.MatchId, "doudizhu", 3, match.Version, now) : match.Snapshot(now, viewer)), ("rooms", JsonValue.Array()), ("serverNowMs", now));
    private bool Fits(ArcadeMatch match, long now) => FitsChannel(match.Channel, now);
    private bool FitsDdz(DoudizhuMatch match, long now) => FitsChannel(match.Channel, now);
    private bool FitsChannel(string channel, long now)
    {
        int extraDirectoryBytes = _ddzMatches.Values.Where(m => m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase) && m.Phase == "lobby")
            .Sum(m => TransferBudget.LineBytes(m.DirectorySnapshot(now).ToJson()));
        return _matches.Values.Where(m => m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase))
            .All(m => (long)TransferBudget.LineBytes(Wire.Serialize(ArcadeProtocol.Event, BlockEvent(m, "finished", now))) * 2 + extraDirectoryBytes + 512 <= options.MaxLineBytes)
            && _ddzMatches.Values.Where(m => m.Channel.Equals(channel, StringComparison.OrdinalIgnoreCase))
                .All(m => m.Players.All(p => (long)TransferBudget.LineBytes(Wire.Serialize(ArcadeProtocol.Event, DdzEvent(m, "finished", p.Id, now))) + TransferBudget.LineBytes(Rooms(channel, now).ToJson()) + 4096 <= options.MaxLineBytes));
    }
    private void NotifyBlocks(ArcadeMatch match, string type, long now) { if (hub.TryGet(match.Channel, out ChannelRoom room)) room.Broadcast(Wire.Serialize(ArcadeProtocol.Event, BlockEvent(match, type, now)), null); }
    private void NotifyDdz(DoudizhuMatch match, string type, long now)
    {
        foreach (DoudizhuMatch.Player player in match.Players)
            if (_membership.TryGetValue(player.Id, out string? id) && id == match.MatchId && _sessions.TryGetValue(player.Id, out ClientSession? session) && !session.SessionToken.IsCancellationRequested)
                session.Send(Wire.Serialize(ArcadeProtocol.Event, DdzEvent(match, type, player.Id, now)));
    }
    private static bool Error(ClientSession sender, JsonValue request, string code) { sender.ReplyError(request, code, code); return true; }
}
