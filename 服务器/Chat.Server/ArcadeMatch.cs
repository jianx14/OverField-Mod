using Chat.Protocol;

namespace Chat.Server;

/// <summary>Pure state machine. Caller serializes access and supplies server time/seed.</summary>
internal sealed class ArcadeMatch(string channel, string hostId, string nick, int danceIndex, int headId = 0)
{
    internal sealed class Player(string id, string nick, int danceIndex, int headId = 0)
    {
        public string Id { get; } = id;
        public string Nick { get; } = nick;
        public int HeadId { get; } = headId;
        public int DanceIndex { get; set; } = danceIndex;
        public bool Alive { get; set; } = true;
        public int Rank { get; set; }
        public string Reason { get; set; } = "";
        public JsonValue Snapshot() => JsonValue.Object(("id", Id), ("nick", Nick), ("headId", HeadId), ("danceIndex", DanceIndex),
            ("alive", Alive), ("rank", Rank), ("reason", Reason));
    }
    public string Channel { get; } = channel;
    public string GameType => "blocks";
    public int MaxPlayers => ArcadeProtocol.MaxPlayers;
    public string MatchId { get; } = Guid.NewGuid().ToString("N");
    public string HostId { get; private set; } = hostId;
    public string Phase { get; private set; } = "lobby";
    public int Seed { get; private set; }
    public long StartAtMs { get; private set; }
    public long PodiumUntilMs { get; private set; }
    public long Version { get; private set; } = 1;
    public List<Player> Players { get; } = [new(hostId, nick, danceIndex, headId)];

    public string? Join(string id, string nick, int danceIndex, int headId = 0)
    {
        // During a round JOIN is an observer snapshot, never a new entrant.
        if (Phase != "lobby" || Players.Any(p => p.Id == id)) return null;
        if (Players.Count >= ArcadeProtocol.MaxPlayers) return "arcade_full";
        Players.Add(new(id, nick, danceIndex, headId)); Version++;
        return null;
    }
    public JsonValue Beacon { get; private set; } = JsonValue.Null;
    public string? SetBeacon(string id, JsonValue value, Func<bool> fits)
    {
        if (id != HostId) return "not_arcade_host";
        if (Phase != "lobby") return "arcade_not_lobby";
        if (!ArcadeBeacon.TryParse(value, out ArcadeBeacon? beacon)) return "bad_arcade_beacon";
        JsonValue previous = Beacon;
        Beacon = beacon!.ToJson();
        if (!fits()) { Beacon = previous; return "arcade_too_large"; }
        Version++;
        return null;
    }
    public string? Start(string id, long now, int seed)
    {
        if (id != HostId) return "not_arcade_host";
        if (Phase != "lobby") return "arcade_not_lobby";
        if (Players.Count < 2) return "arcade_need_players";
        Beacon = JsonValue.Null;
        Seed = seed; StartAtMs = now + ArcadeProtocol.CountdownMs; Phase = "running"; Version++;
        return null;
    }
    public string? Fall(string id, long now)
    {
        if (Phase != "running") return "arcade_not_running";
        if (now < StartAtMs) return "arcade_not_started";
        Player? player = Players.FirstOrDefault(p => p.Id == id);
        if (player is null) return "not_arcade_player";
        if (!player.Alive) return null; // Retried reports are idempotent.
        Eliminate(player, "fall", now); return null;
    }
    public bool Leave(string id, long now, string reason)
    {
        Player? player = Players.FirstOrDefault(p => p.Id == id);
        if (player is null || Phase == "podium") return false;
        if (Phase == "lobby")
        {
            Players.Remove(player);
            if (HostId == id) Beacon = JsonValue.Null;
            if (Players.Count == 0) Phase = "idle";
            else if (HostId == id) HostId = Players[0].Id;
            Version++;
        }
        else if (player.Alive) Eliminate(player, reason, now);
        else return false;
        return true;
    }
    public bool Tick(long now)
    {
        if (Phase != "running" || now < StartAtMs + ArcadeRules.RoundDurationMs) return false;
        // All tiles have disappeared. Server arrival order breaks the timeout tie, preserving one winner.
        foreach (Player player in Players.Where(p => p.Alive).Reverse().ToArray())
        {
            if (Phase != "running") break;
            Eliminate(player, "timeout", now);
        }
        return true;
    }
    private void Eliminate(Player player, string reason, long now)
    {
        player.Rank = Players.Count(p => p.Alive);
        player.Alive = false; player.Reason = reason; Version++;
        Player[] remaining = Players.Where(p => p.Alive).ToArray();
        if (remaining.Length <= 1)
        {
            if (remaining.Length == 1) remaining[0].Rank = 1;
            Beacon = JsonValue.Null;
            Phase = "podium"; PodiumUntilMs = now + ArcadeProtocol.PodiumMs;
            foreach (Player top in Players.Where(p => p.Rank is > 0 and <= 3)) top.DanceIndex = System.Security.Cryptography.RandomNumberGenerator.GetInt32(4);
        }
    }
    public JsonValue DirectorySnapshot(long now) => JsonValue.Object(("exists", Phase != "idle"), ("channel", Channel),
        ("matchId", MatchId), ("phase", Phase), ("hostId", HostId),
        ("gameType", GameType), ("maxPlayers", MaxPlayers),
        ("hostName", Players.FirstOrDefault(p => p.Id == HostId)?.Nick ?? ""),
        ("playerCount", Players.Count), ("version", Version), ("serverNowMs", now), ("beacon", Beacon));
    public JsonValue Snapshot(long now) => JsonValue.Object(("exists", Phase != "idle"), ("channel", Channel), ("matchId", MatchId),
        ("gameType", GameType), ("maxPlayers", MaxPlayers),
        ("phase", Phase), ("hostId", HostId), ("seed", Seed), ("startAtMs", StartAtMs), ("serverNowMs", now),
        ("podiumUntilMs", PodiumUntilMs), ("version", Version), ("beacon", Beacon),
        ("boardWidth", ArcadeProtocol.BoardWidth), ("blockCount", ArcadeProtocol.BlockCount),
        ("stepMs", ArcadeProtocol.StepMs), ("warningMs", ArcadeProtocol.WarningMs),
        ("players", JsonValue.Array(Players.Select(p => p.Snapshot()).ToArray())),
        ("ranking", JsonValue.Array(Players.Where(p => p.Rank > 0).OrderBy(p => p.Rank).Select(p => p.Snapshot()).ToArray())));
}
