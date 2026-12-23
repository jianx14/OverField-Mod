using System.Security.Cryptography;
using Chat.Protocol;

namespace Chat.Server;

internal sealed class DoudizhuMatch(string channel, string hostId, string nick, int headId = 0, long? beans = null)
{
    internal sealed class Player(string id, string nick, int headId, long? beans = null)
    {
        public string Id { get; } = id;
        public string Nick { get; } = nick;
        public int HeadId { get; } = headId;
        public long? Beans { get; set; } = beans is >= 0 ? beans : null;
        public List<int> Hand { get; } = [];
        public JsonValue Summary() => JsonValue.Object(("id", Id), ("nick", Nick), ("headId", HeadId), ("cardCount", Hand.Count), ("beans", Beans.HasValue ? JsonValue.Of(Beans.Value) : JsonValue.Null));
    }

    public string Channel { get; } = channel;
    public string MatchId { get; } = Guid.NewGuid().ToString("N");
    public string HostId { get; private set; } = hostId;
    public string Phase { get; private set; } = "lobby";
    public string GameType => "doudizhu";
    public int MaxPlayers => 3;
    public long Version { get; private set; } = 1;
    public int Seed { get; private set; }
    public long DeadlineMs { get; private set; }
    public long FinishedUntilMs { get; private set; }
    public JsonValue Beacon { get; private set; } = JsonValue.Null;
    public List<Player> Players { get; } = [new(hostId, nick, headId, beans)];
    private readonly List<int> _bottom = [];
    private string _turnId = "";
    private string _lastPlayerId = "";
    private List<int> _lastCards = [];
    private readonly List<(string Id, int Value)> _bids = [];
    private int _bidIndex;
    private int _highestBid;
    private string _highestBidder = "";
    private string _landlordId = "";
    private int _passes;
    private string _winnerSide = "";
    private string _reason = "";
    private int _bombCount;
    private long _settlementCap;

    public string? Join(string id, string nick, int headId, long? beans = null)
    {
        if (Phase != "lobby" || Players.Any(p => p.Id == id)) return null;
        if (Players.Count >= MaxPlayers) return "doudizhu_full";
        Players.Add(new(id, nick, headId, beans)); Version++; return null;
    }

    public bool UpdateBeans(string id, long beans)
    {
        // Finished wallets may report their persisted settlement without changing the frozen stake.
        if (Phase is not ("lobby" or "finished") || beans < 0) return false;
        Player? player = Players.FirstOrDefault(p => p.Id == id);
        if (player is null || player.Beans == beans) return false;
        player.Beans = beans; Version++; return true;
    }

    public string? Start(string id, long now, int seed)
    {
        if (id != HostId) return "not_arcade_host";
        if (Phase != "lobby") return "arcade_not_lobby";
        if (Players.Count != MaxPlayers) return "doudizhu_need_three";
        if (Players.Any(p => p.Beans is null or <= 0)) return "doudizhu_wallet_required";
        _settlementCap = Players.Min(p => p.Beans!.Value); _bombCount = 0;
        Beacon = JsonValue.Null; Seed = seed; Deal(); _bidIndex = 0; _highestBid = 0; _highestBidder = ""; _bids.Clear(); _turnId = Players[0].Id;
        Phase = "bidding"; DeadlineMs = now + 30_000; Version++; return null;
    }

    public string? SetBeacon(string id, JsonValue value, Func<bool> fits)
    {
        if (id != HostId) return "not_arcade_host";
        if (Phase != "lobby") return "arcade_not_lobby";
        if (!ArcadeBeacon.TryParse(value, out ArcadeBeacon? beacon)) return "bad_arcade_beacon";
        JsonValue previous = Beacon; Beacon = beacon!.ToJson();
        if (!fits()) { Beacon = previous; return "arcade_too_large"; }
        Version++; return null;
    }

    private void Deal()
    {
        foreach (Player p in Players) p.Hand.Clear(); _bottom.Clear();
        int[] deck = Enumerable.Range(0, 54).ToArray();
        for (int i = deck.Length - 1; i > 0; i--) { int j = RandomNumberGenerator.GetInt32(i + 1); (deck[i], deck[j]) = (deck[j], deck[i]); }
        for (int i = 0; i < 51; i++) Players[i % 3].Hand.Add(deck[i]);
        _bottom.AddRange(deck.Skip(51));
        foreach (Player p in Players) p.Hand.Sort();
    }

    public string? Bid(string id, int value, long now)
    {
        if (Phase != "bidding") return "doudizhu_not_bidding";
        if (id != _turnId || value is < 0 or > 3) return id != _turnId ? "doudizhu_not_turn" : "bad_bid";
        if (value != 0 && value <= _highestBid) return "bad_bid";
        _bids.Add((id, value)); if (value > _highestBid) { _highestBid = value; _highestBidder = id; }
        _bidIndex++;
        if (_bidIndex >= 3 || value == 3)
        {
            if (_highestBid == 0) { Deal(); _bidIndex = 0; _bids.Clear(); _landlordId = ""; _highestBidder = ""; _turnId = Players[0].Id; DeadlineMs = now + 30_000; Version++; return null; }
            _landlordId = _highestBidder;
            Player landlord = Players.Single(p => p.Id == _landlordId); landlord.Hand.AddRange(_bottom); landlord.Hand.Sort();
            _turnId = _landlordId; _lastCards.Clear(); _lastPlayerId = ""; _passes = 0; Phase = "playing";
        }
        else _turnId = Players[_bidIndex].Id;
        DeadlineMs = now + 30_000; Version++; return null;
    }

    public string? Play(string id, IReadOnlyList<int> cards, long now)
    {
        if (Phase != "playing") return "doudizhu_not_playing";
        if (id != _turnId) return "doudizhu_not_turn";
        if (!DoudizhuRules.TryPattern(cards, out DoudizhuPattern pattern)) return "bad_cards";
        Player player = Players.Single(p => p.Id == id);
        if (cards.Any(c => player.Hand.Count(x => x == c) != 1)) return "cards_not_owned";
        DoudizhuPattern previous = default;
        if (_lastCards.Count > 0 && !DoudizhuRules.TryPattern(_lastCards, out previous)) return "bad_last_cards";
        if (_lastCards.Count > 0 && !DoudizhuRules.Beats(pattern, previous)) return "cards_not_strong";
        foreach (int card in cards) player.Hand.Remove(card);
        _lastCards = cards.ToList(); _lastPlayerId = id; _passes = 0;
        if (pattern.IsBomb) _bombCount++;
        if (player.Hand.Count == 0) { Finish(id, now, "empty_hand"); return null; }
        NextTurn(id); DeadlineMs = now + 30_000; Version++; return null;
    }

    public string? Pass(string id, long now)
    {
        if (Phase != "playing") return "doudizhu_not_playing";
        if (id != _turnId) return "doudizhu_not_turn";
        if (_lastCards.Count == 0) return "cannot_pass";
        _passes++; if (_passes >= 2) { _lastCards.Clear(); _lastPlayerId = ""; _passes = 0; }
        NextTurn(id); DeadlineMs = now + 30_000; Version++; return null;
    }

    private void NextTurn(string id) { int index = Players.FindIndex(p => p.Id == id); _turnId = Players[(index + 1) % 3].Id; }

    private void Finish(string id, long now, string reason)
    {
        _winnerSide = id == _landlordId ? "landlord" : "farmers"; _reason = reason; Phase = "finished"; DeadlineMs = 0; FinishedUntilMs = now + 60_000; Version++;
    }

    public bool Leave(string id, long now, string reason)
    {
        Player? p = Players.FirstOrDefault(x => x.Id == id); if (p is null) return false;
        if (Phase is "finished" or "cancelled") return true;
        if (Phase == "lobby")
        {
            Players.Remove(p);
            if (HostId == id) { Beacon = JsonValue.Null; HostId = Players.FirstOrDefault()?.Id ?? ""; }
            if (Players.Count == 0) Phase = "idle";
            Version++; return true;
        }
        Phase = "cancelled"; _reason = reason; FinishedUntilMs = now + 60_000; DeadlineMs = 0; Version++; return true;
    }

    public bool Tick(long now)
    {
        if (Phase is "bidding" or "playing" && now >= DeadlineMs)
        {
            if (Phase == "bidding") Bid(_turnId, 0, now);
            else
            {
                Player p = Players.Single(x => x.Id == _turnId);
                if (_lastCards.Count > 0) Pass(p.Id, now);
                else Play(p.Id, new[] { p.Hand.OrderBy(DoudizhuRules.Rank).ThenBy(c => c).First() }, now);
            }
            return true;
        }
        return false;
    }

    public JsonValue DirectorySnapshot(long now) => JsonValue.Object(("exists", true), ("channel", Channel), ("matchId", MatchId), ("gameType", GameType), ("maxPlayers", MaxPlayers), ("phase", Phase), ("hostId", HostId), ("hostName", Players.FirstOrDefault(p => p.Id == HostId)?.Nick ?? ""), ("playerCount", Players.Count), ("version", Version), ("serverNowMs", now), ("beacon", Beacon));

    public JsonValue Snapshot(long now, string? viewerId = null, bool publicOnly = false)
    {
        bool member = viewerId != null && Players.Any(p => p.Id == viewerId);
        if (publicOnly || !member) return DirectorySnapshot(now);
        JsonValue[] players = Players.Select(p => p.Summary()).ToArray();
        List<int> hand = Players.Single(p => p.Id == viewerId).Hand;
        JsonValue ddz = JsonValue.Object(("hand", DoudizhuRules.Cards(hand)), ("bottom", _landlordId == "" || Phase == "bidding" ? JsonValue.Array() : DoudizhuRules.Cards(_bottom)), ("landlordId", Phase == "bidding" ? "" : _landlordId), ("turnId", _turnId), ("lastPlayerId", _lastPlayerId), ("lastCards", DoudizhuRules.Cards(_lastCards)), ("bids", JsonValue.Array(_bids.Select(b => JsonValue.Object(("id", b.Id), ("value", b.Value))).ToArray())), ("bombCount", _bombCount), ("multiplier", 1 << _bombCount), ("settlementCap", _settlementCap), ("winnerSide", _winnerSide), ("reason", _reason), ("deadlineMs", DeadlineMs), ("canPass", Phase == "playing" && _lastCards.Count > 0));
        return JsonValue.Object(("exists", true), ("channel", Channel), ("matchId", MatchId), ("gameType", GameType), ("maxPlayers", MaxPlayers), ("phase", Phase), ("hostId", HostId), ("hostName", Players.FirstOrDefault(p => p.Id == HostId)?.Nick ?? ""), ("serverNowMs", now), ("version", Version), ("beacon", Beacon), ("finishedUntilMs", FinishedUntilMs), ("players", JsonValue.Array(players)), ("ddz", ddz));
    }
}
