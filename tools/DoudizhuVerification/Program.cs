using System.Net.Sockets;
using System.Reflection;
using System.Threading.Channels;
using Chat.Protocol;
using Chat.Server;

int checks = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException(name);
    checks++; Console.WriteLine("PASS " + name);
}
int[] R(params int[] ranks)
{
    var used = new Dictionary<int, int>();
    return ranks.Select(rank => { used.TryGetValue(rank, out int count); used[rank] = count + 1; return rank <= 15 ? (rank - 3) * 4 + count : rank == 16 ? 52 : 53; }).ToArray();
}
DoudizhuPattern Pattern(params int[] ranks)
{
    if (!DoudizhuRules.TryPattern(R(ranks), out var pattern)) throw new Exception("Invalid test pattern " + string.Join(",", ranks));
    return pattern;
}

var valid = new (int[] Ranks, DoudizhuKind Kind)[]
{
    ([3], DoudizhuKind.Single), ([17], DoudizhuKind.Single), ([15,15], DoudizhuKind.Pair), ([8,8,8], DoudizhuKind.Triple),
    ([6,6,6,7], DoudizhuKind.TripleSingle), ([10,10,10,11,11], DoudizhuKind.TriplePair),
    ([3,4,5,6,7], DoudizhuKind.Straight), ([10,11,12,13,14], DoudizhuKind.Straight),
    ([3,3,4,4,5,5], DoudizhuKind.PairSequence), ([13,13,13,14,14,14], DoudizhuKind.Airplane),
    ([3,3,3,4,4,4,7,8], DoudizhuKind.AirplaneSingle), ([3,3,3,4,4,4,7,7,8,8], DoudizhuKind.AirplanePair),
    ([3,3,3,4,4,4,7,7], DoudizhuKind.AirplaneSingle),
    ([3,3,3,4,4,4,5,5,5,8,9,10], DoudizhuKind.AirplaneSingle),
    ([3,3,3,4,4,4,5,5,5,8,8,9,9,10,10], DoudizhuKind.AirplanePair),
    ([7,7,7,7,3,4], DoudizhuKind.FourTwo), ([7,7,7,7,3,3], DoudizhuKind.FourTwo),
    ([7,7,7,7,3,3,4,4], DoudizhuKind.FourTwo), ([15,15,15,15], DoudizhuKind.Bomb), ([16,17], DoudizhuKind.Rocket)
};
foreach (var test in valid) Check(DoudizhuRules.TryPattern(R(test.Ranks), out var p) && p.Kind == test.Kind, "recognizes " + test.Kind + " " + string.Join(",", test.Ranks));
foreach (int[] ranks in new int[][] { [], [3,4], [3,3,4,4], [11,12,13,14,15], [12,13,14,16,17], [3,3,4,4,6,6], [3,3,3,5,5,5], [14,14,14,15,15,15], [3,3,3,4,4,4,7], [3,3,3,4,4,4,7,8,8,9], [3,3,3,3,4,4,4,4], [3,3,3,3,4,5,6] })
    Check(!DoudizhuRules.TryPattern(R(ranks), out _), "rejects invalid ranks " + string.Join(",", ranks));
Check(!DoudizhuRules.TryPattern([0,0], out _) && !DoudizhuRules.TryPattern([-1], out _) && !DoudizhuRules.TryPattern([54], out _), "rejects duplicate physical cards and invalid IDs");
Check(DoudizhuRules.Rank(0) == 3 && DoudizhuRules.Rank(51) == 15 && DoudizhuRules.Rank(52) == 16 && DoudizhuRules.Rank(53) == 17, "card ID rank mapping");
Check(DoudizhuRules.Beats(Pattern(4), Pattern(3)) && !DoudizhuRules.Beats(Pattern(3), Pattern(3)), "singles compare strictly");
Check(DoudizhuRules.Beats(Pattern(3,3,3,3), Pattern(17)) && !DoudizhuRules.Beats(Pattern(17), Pattern(3,3,3,3)), "bomb beats normal cards only in bomb direction");
Check(DoudizhuRules.Beats(Pattern(16,17), Pattern(15,15,15,15)) && !DoudizhuRules.Beats(Pattern(15,15,15,15), Pattern(16,17)), "rocket is strongest");
Check(!DoudizhuRules.Beats(Pattern(16,17), Pattern(16,17)), "rocket cannot beat itself");
Check(!DoudizhuRules.Beats(Pattern(4,5,6,7,8,9), Pattern(3,4,5,6,7)), "different straight lengths cannot compare");
Check(DoudizhuRules.Beats(Pattern(4,4,4,5,5,5,8,9), Pattern(3,3,3,4,4,4,16,17)), "airplane compares body rather than wings");
Check(!DoudizhuRules.Beats(Pattern(8,8,8,8,3,3,4,4), Pattern(7,7,7,7,3,4)), "four with two singles differs from two pairs");

long now = 1_000_000;
DoudizhuMatch Pure(long? aBeans = 10_000, long? bBeans = 10_000, long? cBeans = 10_000)
{
    var m = new DoudizhuMatch("a", "a", "甲", 417, aBeans); m.Join("b", "乙", 418, bBeans); m.Join("c", "丙", 419, cBeans); return m;
}
JsonValue D(JsonValue snapshot) => snapshot["ddz"];
int[] Hand(JsonValue snapshot) => D(snapshot)["hand"].Items.Select(c => (int)c.AsInt64()!).ToArray();
long? Beans(JsonValue snapshot, string id) => snapshot["players"].Items.Single(p => p.GetString("id") == id).GetInt64("beans");
var legacyWallet = new DoudizhuMatch("a", "a", "甲"); legacyWallet.Join("b", "乙", 0); legacyWallet.Join("c", "丙", 0);
string walletBefore = legacyWallet.Snapshot(now, "a").ToJson();
Check(Beans(legacyWallet.Snapshot(now, "a"), "a") == null && legacyWallet.Start("a", now, 1) == "doudizhu_wallet_required" && legacyWallet.Snapshot(now, "a").ToJson() == walletBefore, "legacy callers can join but missing wallets reject start atomically");
legacyWallet.UpdateBeans("a", 1000); legacyWallet.UpdateBeans("b", 2000);
Check(legacyWallet.Start("a", now, 1) == "doudizhu_wallet_required", "every player must report a wallet before starting");
long walletVersion = legacyWallet.Version;
Check(!legacyWallet.UpdateBeans("outsider", 500) && !legacyWallet.UpdateBeans("a", -1) && !legacyWallet.UpdateBeans("a", 1000) && legacyWallet.Version == walletVersion, "unknown, negative and unchanged balance reports do not mutate lobby version");
Check(legacyWallet.UpdateBeans("c", 0) && legacyWallet.Version == walletVersion + 1 && legacyWallet.Start("a", now, 1) == "doudizhu_wallet_required", "reported zero balance is visible but cannot start");
Check(legacyWallet.UpdateBeans("c", 1) && legacyWallet.Start("a", now, 1) == null && D(legacyWallet.Snapshot(now, "a")).GetInt64("settlementCap") == 1, "one bean permits a zero-stake round with integer half-cap");
foreach (int minimumSeat in Enumerable.Range(0, 3))
{
    long[] balances = [9000, 8000, 7000]; balances[minimumSeat] = 501;
    var capped = Pure(balances[0], balances[1], balances[2]); capped.Start("a", now, 1);
    Check(D(capped.Snapshot(now, "a")).GetInt64("settlementCap") == 501, "settlement cap includes minimum balance at seat " + minimumSeat);
}
var frozen = Pure(9_000_000_000, long.MaxValue, 4_000_000_001); frozen.Start("a", now, 1);
walletVersion = frozen.Version;
Check(!frozen.UpdateBeans("c", 1) && frozen.Version == walletVersion && Beans(frozen.Snapshot(now, "a"), "c") == 4_000_000_001 && D(frozen.Snapshot(now, "a")).GetInt64("settlementCap") == 4_000_000_001, "bidding freezes minimum balance without truncating Int64 wallets");
frozen.Bid("a", 3, now); walletVersion = frozen.Version;
Check(!frozen.UpdateBeans("a", long.MaxValue) && frozen.Version == walletVersion && D(frozen.Snapshot(now, "c")).GetInt64("settlementCap") == 4_000_000_001, "playing ignores wallet updates and preserves frozen cap");
var pure = Pure();
Check(pure.Start("b", now, 1) == "not_arcade_host", "only host starts");
Check(pure.Start("a", now, 1) == null && pure.Phase == "bidding", "three players start bidding");
var initialHands = pure.Players.SelectMany(p => p.Hand).ToArray();
Check(initialHands.Length == 51 && initialHands.Distinct().Count() == 51 && pure.Players.All(p => p.Hand.Count == 17), "deals 17 unique cards to each player");
Check(D(pure.Snapshot(now, "a"))["bottom"].Items.Count == 0 && !pure.Snapshot(now, "a").TryGetProperty("seed", out _), "bidding hides bottom and shuffle information");
string before = pure.Snapshot(now, "a").ToJson();
Check(pure.Bid("b", 3, now) == "doudizhu_not_turn" && pure.Snapshot(now, "a").ToJson() == before, "out-of-turn bid is atomic");
Check(pure.Bid("a", -1, now) == "bad_bid" && pure.Snapshot(now, "a").ToJson() == before, "bad bid leaves version and cards untouched");
pure.Bid("a", 0, now); pure.Bid("b", 0, now); pure.Bid("c", 0, now);
Check(pure.Phase == "bidding" && D(pure.Snapshot(now, "a"))["bids"].Items.Count == 0 && !pure.Players[0].Hand.SequenceEqual(initialHands.Take(17)), "all pass reshuffles and resets auction");
pure.Bid("a", 1, now); before = pure.Snapshot(now, "a").ToJson();
Check(pure.Bid("b", 1, now) == "bad_bid" && pure.Snapshot(now, "a").ToJson() == before, "nonzero auction bids must increase");
pure.Bid("b", 2, now); pure.Bid("c", 0, now);
Check(pure.Phase == "playing" && D(pure.Snapshot(now, "a")).GetString("landlordId") == "b" && pure.Players[1].Hand.Count == 20, "highest bid becomes landlord with twenty cards");
Check(D(pure.Snapshot(now, "a")).GetString("turnId") == "b" && D(pure.Snapshot(now, "c"))["bottom"].Items.Count == 3 && pure.Players.SelectMany(p => p.Hand).Distinct().Count() == 54, "landlord leads and bottom becomes visible");
before = pure.Snapshot(now, "b").ToJson();
Check(pure.Pass("b", now) == "cannot_pass" && pure.Snapshot(now, "b").ToJson() == before, "leader cannot pass");
int notOwned = Enumerable.Range(0, 54).First(c => !pure.Players[1].Hand.Contains(c));
Check(pure.Play("b", [notOwned], now) == "cards_not_owned" && pure.Snapshot(now, "b").ToJson() == before, "unowned cards rejected without mutation");
int rounds = 0;
while (pure.Phase == "playing" && rounds++ < 100)
{
    string turn = D(pure.Snapshot(now, "b")).GetString("turnId")!;
    string? error = turn == "b" ? pure.Play(turn, [pure.Players[1].Hand.Min()], now) : pure.Pass(turn, now);
    if (error != null) throw new Exception("pure full game " + error);
}
Check(pure.Phase == "finished" && D(pure.Snapshot(now, "a")).GetString("winnerSide") == "landlord" && pure.Players[1].Hand.Count == 0, "complete game settles landlord victory without podium");
Check(pure.FinishedUntilMs == now + 60_000 && !pure.Tick(now + 999_999), "finished game preserves state for sixty second lifecycle");
Check(D(pure.Snapshot(now, "a")).GetInt64("bombCount") == 0 && D(pure.Snapshot(now, "b")).GetInt64("multiplier") == 1, "ordinary-card game retains zero bombs and multiplier one through finish");
string finishedDdz = D(pure.Snapshot(now, "a")).ToJson(); walletVersion = pure.Version;
Check(pure.UpdateBeans("b", 4_000_000_001) && pure.Version == walletVersion + 1 && Beans(pure.Snapshot(now, "a"), "b") == 4_000_000_001 && Beans(pure.Snapshot(now, "a"), "a") == 10_000 && Beans(pure.Snapshot(now, "a"), "c") == 10_000, "finished member can refresh only its own reported Int64 balance");
Check(D(pure.Snapshot(now, "a")).ToJson() == finishedDdz && pure.FinishedUntilMs == now + 60_000 && pure.Phase == "finished", "finished balance refresh preserves frozen cap, cards, winner, multiplier and expiry");
walletVersion = pure.Version; before = pure.Snapshot(now, "a").ToJson();
Check(!pure.UpdateBeans("outsider", 123) && !pure.UpdateBeans("b", -1) && !pure.UpdateBeans("b", 4_000_000_001) && pure.Version == walletVersion && pure.Snapshot(now, "a").ToJson() == before, "finished unknown, negative and unchanged reports leave snapshot and version untouched");
Check(pure.UpdateBeans("a", 0) && Beans(pure.Snapshot(now, "b"), "a") == 0 && D(pure.Snapshot(now, "b")).GetInt64("settlementCap") == 10_000, "finished zero balance remains display data and cannot recalculate the frozen cap");
var timeout = Pure(); timeout.Start("a", now, 1);
Check(!timeout.Tick(now + 29_999) && timeout.Tick(now + 30_000) && D(timeout.Snapshot(now, "a"))["bids"].Items[0].GetInt64("value") == 0, "auction timeout passes exactly at deadline");
timeout.Bid("b", 3, now + 30_000);
int lowest = timeout.Players[1].Hand.Min(); timeout.Tick(now + 60_000);
Check(D(timeout.Snapshot(now, "a"))["lastCards"].Items.Single().AsInt64() == lowest, "leader timeout plays lowest single");
timeout.Tick(now + 90_000);
Check(D(timeout.Snapshot(now, "a")).GetString("turnId") == "a", "following timeout passes rather than playing a stronger card");
var farmer = Pure(); farmer.Start("a", now, 1); farmer.Bid("a", 3, now);
farmer.Players[0].Hand.Clear(); farmer.Players[0].Hand.Add(0); farmer.Players[1].Hand.Clear(); farmer.Players[1].Hand.Add(4);
farmer.Play("a", [0], now); // landlord wins on last card.
Check(D(farmer.Snapshot(now, "b")).GetString("winnerSide") == "landlord", "last card settles immediately");
farmer = Pure(); farmer.Start("a", now, 1); farmer.Bid("a", 3, now);
farmer.Players[0].Hand.Clear(); farmer.Players[0].Hand.AddRange([0,1]); farmer.Players[1].Hand.Clear(); farmer.Players[1].Hand.Add(4);
farmer.Play("a", [0], now); farmer.Play("b", [4], now);
Check(farmer.Phase == "finished" && D(farmer.Snapshot(now, "c")).GetString("winnerSide") == "farmers", "either farmer emptying hand wins for both farmers");
var cancelledBid = Pure(); cancelledBid.Start("a", now, 1); cancelledBid.Bid("a", 1, now); cancelledBid.Leave("b", now, "disconnect");
Check(D(cancelledBid.Snapshot(now, "a"))["bottom"].Items.Count == 0 && D(cancelledBid.Snapshot(now, "a")).GetString("landlordId") == "", "cancelled unfinished auction never reveals bottom cards or provisional landlord");
before = cancelledBid.Snapshot(now, "a").ToJson();
Check(!cancelledBid.UpdateBeans("a", 123) && cancelledBid.Snapshot(now, "a").ToJson() == before, "cancelled match still rejects balance refreshes without changing its snapshot");
var lobby = Pure(); lobby.Leave("a", now, "left");
Check(lobby.Phase == "lobby" && lobby.HostId == "b" && lobby.Players.Count == 2 && lobby.Snapshot(now, "b").GetString("hostName") == "乙", "lobby host leave transfers authority without cancelling");
lobby.Leave("b", now, "left"); lobby.Leave("c", now, "left");
Check(lobby.Phase == "idle" && lobby.Players.Count == 0, "empty lobby releases room immediately");
var contest = Pure(); contest.Start("a", now, 1); contest.Bid("a", 3, now);
contest.Players[0].Hand.Clear(); contest.Players[0].Hand.AddRange([0,1,16]);
contest.Players[1].Hand.Clear(); contest.Players[1].Hand.AddRange([4,5,6,7,20]);
contest.Players[2].Hand.Clear(); contest.Players[2].Hand.AddRange([8,9,24]);
contest.Play("a", [0,1], now); before = contest.Snapshot(now, "b").ToJson();
Check(contest.Play("b", [20], now) == "cards_not_strong" && contest.Snapshot(now, "b").ToJson() == before, "owned cards of wrong type cannot beat previous pair and do not mutate state");
Check(contest.Play("b", [4,5,6,7], now) == null && contest.Players[1].Hand.SequenceEqual([20]), "bomb overrides ordinary pair and removes exactly submitted cards");
before = contest.Snapshot(now, "c").ToJson();
Check(contest.Play("c", [8,9], now) == "cards_not_strong" && contest.Snapshot(now, "c").ToJson() == before, "ordinary higher pair cannot beat a bomb and leaves state untouched");
Check(contest.Play("a", [16], now) == "doudizhu_not_turn" && contest.Snapshot(now, "c").ToJson() == before, "out-of-turn play is rejected atomically");
contest.Pass("c", now); contest.Pass("a", now);
Check(D(contest.Snapshot(now, "b")).GetString("turnId") == "b" && D(contest.Snapshot(now, "b")).GetString("lastPlayerId") == "" && D(contest.Snapshot(now, "b"))["lastCards"].Items.Count == 0, "two passes clear table and return control to last successful player");
Check(D(contest.Snapshot(now, "a")).GetInt64("bombCount") == 1 && D(contest.Snapshot(now, "b")).GetInt64("multiplier") == 2, "successful bomb doubles multiplier and passes preserve count");

foreach (int[] fourTwo in new[] { R(7,7,7,7,3,4), R(7,7,7,7,3,3,4,4) })
{
    var four = Pure(); four.Start("a", now, 1); four.Bid("a", 3, now);
    four.Players[0].Hand.Clear(); four.Players[0].Hand.AddRange(fourTwo);
    Check(four.Play("a", fourTwo, now) == null && four.Phase == "finished" && D(four.Snapshot(now, "a")).GetInt64("bombCount") == 0 && D(four.Snapshot(now, "a")).GetInt64("multiplier") == 1, "four-with-two is not a bomb with " + fourTwo.Length + " cards");
}
var bombs = Pure(5001, 301, 10_000); bombs.Start("a", now, 1); bombs.Bid("a", 3, now);
bombs.Players[0].Hand.Clear(); bombs.Players[0].Hand.AddRange(R(7,7,7,7,3));
bombs.Players[1].Hand.Clear(); bombs.Players[1].Hand.AddRange(R(6,6,6,6,8,8,8,8,4));
bombs.Players[2].Hand.Clear(); bombs.Players[2].Hand.AddRange(R(16,17));
Check(D(bombs.Snapshot(now, "a")).GetInt64("bombCount") == 0 && D(bombs.Snapshot(now, "a")).GetInt64("multiplier") == 1, "starting a hand initializes bomb count and multiplier");
string bombBefore = bombs.Snapshot(now, "a").ToJson();
Check(bombs.Play("b", R(8,8,8,8), now) == "doudizhu_not_turn" && bombs.Snapshot(now, "a").ToJson() == bombBefore, "out-of-turn bomb never changes count");
Check(bombs.Play("a", R(5,5,5,5), now) == "cards_not_owned" && bombs.Snapshot(now, "a").ToJson() == bombBefore, "unowned bomb never changes count");
Check(bombs.Play("a", [16,16,16,16], now) == "bad_cards" && bombs.Snapshot(now, "a").ToJson() == bombBefore, "invalid duplicate-card bomb never changes count");
Check(bombs.Play("a", R(7,7,7,7), now) == null && D(bombs.Snapshot(now, "a")).GetInt64("bombCount") == 1 && D(bombs.Snapshot(now, "a")).GetInt64("multiplier") == 2, "first legal four-card bomb produces multiplier two");
bombBefore = bombs.Snapshot(now, "b").ToJson();
Check(bombs.Play("b", R(6,6,6,6), now) == "cards_not_strong" && bombs.Snapshot(now, "b").ToJson() == bombBefore, "owned weaker bomb never changes count");
Check(bombs.Play("b", R(8,8,8,8), now) == null && D(bombs.Snapshot(now, "a")).GetInt64("bombCount") == 2 && D(bombs.Snapshot(now, "a")).GetInt64("multiplier") == 4, "second legal bomb compounds multiplier to four");
Check(bombs.Play("c", R(16,17), now) == null && bombs.Phase == "finished" && D(bombs.Snapshot(now, "a")).GetInt64("bombCount") == 3 && D(bombs.Snapshot(now, "a")).GetInt64("multiplier") == 8 && D(bombs.Snapshot(now, "a")).GetString("winnerSide") == "farmers", "winning rocket is counted before final snapshot and doubles multiplier");
Check(new[] { "a", "b", "c" }.All(id => D(bombs.Snapshot(now + 1000, id)).GetInt64("bombCount") == 3 && D(bombs.Snapshot(now + 1000, id)).GetInt64("multiplier") == 8 && D(bombs.Snapshot(now + 1000, id)).GetInt64("settlementCap") == 301), "reconnected snapshots for all seats preserve final bomb count, multiplier and cap");
var finalBomb = Pure(); finalBomb.Start("a", now, 1); finalBomb.Bid("a", 3, now);
finalBomb.Players[0].Hand.Clear(); finalBomb.Players[0].Hand.AddRange(R(3,3,3,3));
Check(finalBomb.Play("a", R(3,3,3,3), now) == null && finalBomb.Phase == "finished" && D(finalBomb.Snapshot(now, "b")).GetInt64("bombCount") == 1 && D(finalBomb.Snapshot(now, "b")).GetInt64("multiplier") == 2, "winning four-card bomb is included in final multiplier");

// Exercise the real relay, real channel membership, and real ClientSession outbound queues.
var options = new ServerOptions { OutboundQueueCapacity = 10000 };
var hub = new ChatHub(); var relay = new ArcadeRelay(options, hub);
var users = new List<ClientSession>();
var history = new Dictionary<string, List<(string Command, JsonValue Payload)>>();
var reportedBeans = new Dictionary<string, long?>();
ClientSession User(string name, long? beanBalance = 10_000)
{
    var user = new ClientSession(new TcpClient(), options) { Nick = name };
    user.Channels["a"] = 0; user.Channels["b"] = 0; hub.GetOrCreate("a").Add(user); hub.GetOrCreate("b").Add(user);
    users.Add(user); history.Add(user.SessionId, []); reportedBeans.Add(user.SessionId, beanBalance); return user;
}
void Drain()
{
    foreach (var user in users)
    {
        var queue = (Channel<string>)typeof(ClientSession).GetField("_outbound", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(user)!;
        while (queue.Reader.TryRead(out string? line))
        {
            if (!Wire.TryParse(line, out string command, out JsonValue payload, out _)) throw new Exception("invalid outbound frame");
            history[user.SessionId].Add((command, payload));
        }
    }
}
int requestId = 0;
JsonValue Call(ClientSession user, string action, string? match = null, params (string, JsonValue)[] extras)
{
    int id = ++requestId;
    var fields = new List<(string, JsonValue)> { ("channel", "a"), ("action", action), ("id", id) };
    if (action is "create" or "join" && reportedBeans[user.SessionId].HasValue && !extras.Any(p => p.Item1 == "beanBalance")) fields.Add(("beanBalance", reportedBeans[user.SessionId]!.Value));
    if (match != null) fields.Add(("matchId", match)); fields.AddRange(extras);
    relay.Handle(user, JsonValue.Object(fields.ToArray())); Drain();
    return history[user.SessionId].Single(p => p.Payload.GetInt64("id") == id && p.Command is "OK" or "ERR").Payload;
}
string Room(JsonValue reply) => reply["arcade"].GetString("matchId")!;
void ClearEvents() { Drain(); foreach (var h in history.Values) h.Clear(); }
int EventCount(ClientSession u) => history[u.SessionId].Count(p => p.Command == ArcadeProtocol.Event);
JsonValue LastEvent(ClientSession u) => history[u.SessionId].Last(p => p.Command == ArcadeProtocol.Event).Payload;
var walletA = User("钱包甲", null); var walletB = User("钱包乙", null); var walletC = User("钱包丙", null); var walletOutsider = User("钱包旁观", null);
string walletRoom = Room(Call(walletA, "create", null, ("gameType", "doudizhu")));
Call(walletB, "join", walletRoom); Call(walletC, "join", walletRoom);
Check(Call(walletA, "start", walletRoom).GetString("code") == "doudizhu_wallet_required" && Call(walletA, "snapshot", walletRoom)["arcade"]["players"].Items.All(p => p["beans"].Kind == JsonKind.Null), "relay allows legacy lobby membership but requires all wallets at start");
long relayWalletVersion = Call(walletA, "snapshot", walletRoom)["arcade"].GetInt64("version")!.Value;
Call(walletOutsider, "snapshot", walletRoom, ("beanBalance", 1234), ("playerId", walletA.SessionId));
Check(Call(walletA, "snapshot", walletRoom)["arcade"].GetInt64("version") == relayWalletVersion && Beans(Call(walletA, "snapshot", walletRoom)["arcade"], walletA.SessionId) == null, "outsider snapshot cannot report a member's balance");
JsonValue walletSnapshot = Call(walletA, "snapshot", walletRoom, ("beanBalance", 1001), ("playerId", walletB.SessionId), ("targetId", walletC.SessionId))["arcade"];
Check(Beans(walletSnapshot, walletA.SessionId) == 1001 && Beans(walletSnapshot, walletB.SessionId) == null && Beans(walletSnapshot, walletC.SessionId) == null && walletSnapshot.GetInt64("version") == relayWalletVersion + 1, "balance reports always update authenticated sender and ignore target IDs");
relayWalletVersion = walletSnapshot.GetInt64("version")!.Value; ClearEvents();
Call(walletA, "snapshot", walletRoom, ("beanBalance", 1001)); Call(walletA, "snapshot", walletRoom, ("beanBalance", 1001));
Check(Call(walletA, "snapshot", walletRoom)["arcade"].GetInt64("version") == relayWalletVersion && EventCount(walletA) == 0 && EventCount(walletB) == 0, "unchanged polling balance produces neither new versions nor events");
foreach (JsonValue balance in new JsonValue[] { -1, "100", JsonValue.Null, JsonValue.True, JsonValue.Of(0.5), JsonValue.Of(1e30) })
    Check(Call(walletA, "snapshot", walletRoom, ("beanBalance", balance)).GetString("code") == "bad_doudizhu_wallet" && Call(walletA, "snapshot", walletRoom)["arcade"].GetInt64("version") == relayWalletVersion, "rejects invalid wallet payload without mutation " + balance.ToJson());
Call(walletB, "join", walletRoom, ("beanBalance", long.MaxValue)); Call(walletC, "snapshot", walletRoom, ("beanBalance", 0));
Check(Call(walletA, "start", walletRoom, ("beanBalance", 2001)).GetString("code") == "doudizhu_wallet_required" && Beans(Call(walletA, "snapshot", walletRoom)["arcade"], walletA.SessionId) == 2001, "start receives latest host balance and rejects another player's zero wallet");
Call(walletC, "snapshot", walletRoom, ("beanBalance", 3001));
walletSnapshot = Call(walletA, "start", walletRoom, ("beanBalance", 1))["arcade"];
Check(walletSnapshot.GetString("phase") == "bidding" && D(walletSnapshot).GetInt64("settlementCap") == 1 && Beans(walletSnapshot, walletA.SessionId) == 1 && Beans(walletSnapshot, walletB.SessionId) == long.MaxValue, "successful start freezes latest minimum including Int64 join balance");
relayWalletVersion = walletSnapshot.GetInt64("version")!.Value;
walletSnapshot = Call(walletA, "snapshot", walletRoom, ("beanBalance", 999_999))["arcade"];
Check(walletSnapshot.GetInt64("version") == relayWalletVersion && Beans(walletSnapshot, walletA.SessionId) == 1 && D(walletSnapshot).GetInt64("settlementCap") == 1, "bidding snapshot ignores wallet changes after cap is frozen");
Call(walletA, "bid", walletRoom, ("value", 3), ("beanBalance", 5000));
var relayWalletMatch = ((Dictionary<string, DoudizhuMatch>)typeof(ArcadeRelay).GetField("_ddzMatches", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(relay)!)[walletRoom];
relayWalletMatch.Players[0].Hand.Clear(); relayWalletMatch.Players[0].Hand.AddRange(R(7,7,7,7,3));
relayWalletMatch.Players[1].Hand.Clear(); relayWalletMatch.Players[1].Hand.AddRange(R(8,8,8,8,4));
relayWalletMatch.Players[2].Hand.Clear(); relayWalletMatch.Players[2].Hand.AddRange(R(16,17,5));
Call(walletA, "play", walletRoom, ("cards", DoudizhuRules.Cards(R(7,7,7,7))), ("beanBalance", 6000));
Call(walletB, "play", walletRoom, ("cards", DoudizhuRules.Cards(R(8,8,8,8))), ("beanBalance", 0));
Call(walletC, "play", walletRoom, ("cards", DoudizhuRules.Cards(R(16,17))), ("beanBalance", 0));
Call(walletA, "pass", walletRoom, ("beanBalance", 7000)); Call(walletB, "pass", walletRoom, ("beanBalance", 8000));
Call(walletC, "play", walletRoom, ("cards", DoudizhuRules.Cards(R(5))));
walletSnapshot = Call(walletA, "snapshot", walletRoom)["arcade"];
Check(walletSnapshot.GetString("phase") == "finished" && D(walletSnapshot).GetInt64("bombCount") == 3 && D(walletSnapshot).GetInt64("multiplier") == 8 && D(walletSnapshot).GetInt64("settlementCap") == 1 && Beans(walletSnapshot, walletA.SessionId) == 1 && Beans(walletSnapshot, walletB.SessionId) == long.MaxValue, "bid, play and pass cannot modify frozen balances or bomb history during play");
walletSnapshot = Call(walletA, "join", walletRoom, ("beanBalance", 9000))["arcade"];
Check(Beans(walletSnapshot, walletA.SessionId) == 9000 && Beans(walletSnapshot, walletB.SessionId) == long.MaxValue && D(walletSnapshot).GetInt64("settlementCap") == 1 && D(walletSnapshot).GetInt64("multiplier") == 8, "finished rejoin refreshes sender balance without changing bomb multiplier or frozen cap");
Check(new[] { walletA, walletB, walletC }.All(u => D(Call(u, "snapshot", walletRoom)["arcade"]).GetInt64("bombCount") == 3 && D(LastEvent(u)["arcade"]).GetInt64("multiplier") == 8), "relay final events and reconnect snapshots agree for every participant");
Call(walletA, "leave", walletRoom); Call(walletB, "leave", walletRoom); Call(walletC, "leave", walletRoom); ClearEvents();
var a = User("地主甲"); var b = User("农民乙"); var c = User("农民丙"); var d = User("桌二甲"); var e = User("桌二乙"); var f = User("桌二丙"); var outsider = User("同频道旁观");
string room1 = Room(Call(a, "create", null, ("gameType", "doudizhu"), ("headId", 417)));
Check(EventCount(outsider) == 0 && EventCount(b) == 0 && EventCount(a) == 1, "creation event reaches only creator, not same-channel strangers");
JsonValue publicLobby = Call(outsider, "snapshot", room1)["arcade"];
Check(publicLobby.GetString("gameType") == "doudizhu" && publicLobby.GetInt64("maxPlayers") == 3 && !publicLobby.TryGetProperty("players", out _) && !publicLobby.TryGetProperty("state", out _) && !publicLobby.TryGetProperty("seed", out _), "nonmember lobby query returns only public metadata");
var directory = Call(outsider, "snapshot")["rooms"].Items.Single();
Check(directory.GetString("matchId") == room1 && !directory.TryGetProperty("players", out _) && !directory.TryGetProperty("state", out _), "ordinary snapshot discovers only public lobby summary");
Check(Call(a, "start", room1).GetString("code") == "doudizhu_need_three", "one player cannot start");
Call(b, "join", room1, ("headId", 418));
Check(Call(a, "start", room1).GetString("code") == "doudizhu_need_three", "two players cannot start");
Call(c, "join", room1, ("headId", 419));
Check(Call(outsider, "join", room1).GetString("code") == "doudizhu_full", "fourth player is rejected");
string room2 = Room(Call(d, "create", null, ("gameType", "doudizhu"))); Call(e, "join", room2); Call(f, "join", room2);
ClearEvents();
Call(a, "start", room1);
Check(new[] { a,b,c }.All(u => EventCount(u) == 1) && new[] { d,e,f,outsider }.All(u => EventCount(u) == 0), "start event is restricted to exact match connections");
var aHand = Hand(LastEvent(a)["arcade"]); var bHand = Hand(LastEvent(b)["arcade"]); var cHand = Hand(LastEvent(c)["arcade"]);
Check(aHand.Length == 17 && bHand.Length == 17 && cHand.Length == 17 && aHand.Concat(bHand).Concat(cHand).Distinct().Count() == 51, "same start generates individualized disjoint private hands");
Check(LastEvent(a)["arcade"]["players"].Items.All(p => p.GetInt64("cardCount") == 17 && p.GetInt64("beans") == 10_000 && p["hand"].IsUndefined) && LastEvent(a)["arcade"]["players"].Items[0].GetInt64("headId") == 417, "players expose portraits, reported beans and counts, never other hands");
Check(Call(outsider, "snapshot", room1).GetString("code") == "doudizhu_forbidden" && Call(d, "snapshot", room1).GetString("code") == "doudizhu_forbidden", "stranger and other match member cannot query a running game");
Check(Call(outsider, "snapshot")["rooms"].Items.All(p => p.GetString("matchId") != room1), "active DDZ room disappears from public lobby directory");
Check(Call(b, "bid", room1, ("value", 3)).GetString("code") == "doudizhu_not_turn", "relay rejects out-of-turn bid");
string versioned = Call(a, "snapshot", room1)["arcade"].GetInt64("version").ToString()!;
foreach (JsonValue bid in new JsonValue[] { -1, 4, "3", JsonValue.Of(1.5), JsonValue.Null, JsonValue.True })
    Check(Call(a, "bid", room1, ("value", bid)).GetString("code") == "bad_bid", "rejects invalid bid payload " + bid.ToJson());
Check(Call(a, "snapshot", room1)["arcade"].GetInt64("version").ToString() == versioned, "invalid bids never mutate version");
Call(a, "bid", room1, ("value", 3));
Check(Call(a, "snapshot", room1)["arcade"].GetString("phase") == "playing", "bid three immediately determines landlord");
long beforeVersion = Call(a, "snapshot", room1)["arcade"].GetInt64("version")!.Value;
foreach (JsonValue cards in new JsonValue[] { JsonValue.Null, "0", JsonValue.Array(), JsonValue.Array(0,0), JsonValue.Array(-1), JsonValue.Array(54), JsonValue.Array("0"), JsonValue.Array(JsonValue.Of(0.5)) })
    Check(Call(a, "play", room1, ("cards", cards)).GetString("code") == "bad_cards", "rejects invalid cards payload " + cards.ToJson());
Check(Call(a, "snapshot", room1)["arcade"].GetInt64("version") == beforeVersion, "invalid card payloads never mutate version");
Check(Call(a, "pass", room1).GetString("code") == "cannot_pass", "relay rejects leading pass");
Check(Call(outsider, "play", room1, ("cards", JsonValue.Array(0))).GetString("code") == "not_arcade_player", "outsider cannot submit card actions");
Call(d, "start", room2); Call(d, "bid", room2, ("value", 3));
ClearEvents();
JsonValue snap1 = Call(a, "snapshot", room1)["arcade"]; int leadCard = Hand(snap1).Min();
Call(a, "play", room1, ("cards", DoudizhuRules.Cards([leadCard])));
Check(new[] { d,e,f,outsider }.All(u => EventCount(u) == 0), "card-play event never crosses same-channel match boundary");
Check(Call(d, "snapshot", room2)["arcade"].GetString("phase") == "playing" && Hand(Call(d, "snapshot", room2)["arcade"]).Length == 20, "other match is unchanged by first match play");
Call(b, "pass", room1); Call(c, "pass", room1);
Check(D(Call(a, "snapshot", room1)["arcade"])["lastCards"].Items.Count == 0 && D(Call(a, "snapshot", room1)["arcade"]).GetBoolean("canPass") == false, "two passes reset trick and allow original leader any pattern");

// Concurrent complete games through real requests, with independent full hands.
var rawReplies = new List<JsonValue>();
async Task Complete(ClientSession host, ClientSession second, ClientSession third, string room)
{
    await Task.Yield();
    var own = host.SessionId;
    for (int i = 0; i < 60; i++)
    {
        JsonValue snapshot;
        lock (history) snapshot = Call(host, "snapshot", room)["arcade"];
        if (snapshot.GetString("phase") == "finished") return;
        string turn = D(snapshot).GetString("turnId")!;
        ClientSession actor = new[] { host,second,third }.Single(u => u.SessionId == turn);
        lock (history)
        {
            var result = Call(actor, turn == own ? "play" : "pass", room, turn == own ? ("cards", DoudizhuRules.Cards([Hand(snapshot).Min()])) : ("unused", JsonValue.Null));
            if (result.GetString("code") != null) throw new Exception("complete game: " + result.ToJson());
            rawReplies.Add(result);
        }
    }
    throw new Exception("game failed to finish");
}
await Task.WhenAll(Complete(a,b,c,room1), Complete(d,e,f,room2));
Check(Call(a, "snapshot", room1)["arcade"].GetString("phase") == "finished" && Call(d, "snapshot", room2)["arcade"].GetString("phase") == "finished", "two concurrent complete games finish independently");
Check(history[outsider.SessionId].All(p => p.Command != ArcadeProtocol.Event), "spectator receives no DDZ events across entire concurrent games");
Check(new[] { a,b,c }.All(u => history[u.SessionId].Where(p => p.Command == ArcadeProtocol.Event).All(p => p.Payload["arcade"].GetString("matchId") == room1)) && new[] { d,e,f }.All(u => history[u.SessionId].Where(p => p.Command == ArcadeProtocol.Event).All(p => p.Payload["arcade"].GetString("matchId") == room2)), "each connection receives events for only its own match");
Check(Call(outsider, "snapshot", room1).GetString("code") == "doudizhu_forbidden", "finished hand data remains inaccessible to nonmembers");
JsonValue finalSnapshot = Call(a, "snapshot", room1)["arcade"];
string finalDdz = D(finalSnapshot).ToJson(); long finalVersion = finalSnapshot.GetInt64("version")!.Value;
ClearEvents();
finalSnapshot = Call(a, "snapshot", room1, ("beanBalance", 10_600), ("playerId", b.SessionId), ("targetId", c.SessionId))["arcade"];
Check(finalSnapshot.GetString("phase") == "finished" && finalSnapshot.GetInt64("version") == finalVersion + 1 && Beans(finalSnapshot, a.SessionId) == 10_600 && Beans(finalSnapshot, b.SessionId) == 10_000 && Beans(finalSnapshot, c.SessionId) == 10_000, "finished settlement report updates authenticated sender and ignores other seat target IDs");
Check(new[] { a,b,c }.All(u => EventCount(u) == 1) && new[] { d,e,f,outsider }.All(u => EventCount(u) == 0), "finished balance refresh broadcasts exactly once to original match members only");
Check(new[] { a,b,c }.All(u => Beans(LastEvent(u)["arcade"], a.SessionId) == 10_600 && LastEvent(u)["arcade"]["players"].Items.All(p => p["hand"].IsUndefined)), "all finished members receive the reported seat balance without exposing private hands");
Check(D(finalSnapshot).ToJson() == finalDdz && D(finalSnapshot).GetInt64("settlementCap") == 10_000, "finished report leaves result, original settlement cap and final cards unchanged");
Call(b, "snapshot", room1, ("beanBalance", 9700)); Call(c, "snapshot", room1, ("beanBalance", 9700));
finalSnapshot = Call(a, "snapshot", room1)["arcade"]; finalVersion = finalSnapshot.GetInt64("version")!.Value;
Check(Beans(finalSnapshot, a.SessionId) == 10_600 && Beans(finalSnapshot, b.SessionId) == 9700 && Beans(finalSnapshot, c.SessionId) == 9700 && D(finalSnapshot).GetInt64("settlementCap") == 10_000, "each finished seat refreshes its reported wallet independently while cap stays at start value");
ClearEvents(); Call(a, "snapshot", room1, ("beanBalance", 10_600)); Call(b, "snapshot", room1, ("beanBalance", 9700));
Check(Call(a, "snapshot", room1)["arcade"].GetInt64("version") == finalVersion && users.All(u => EventCount(u) == 0), "unchanged finished wallet polling causes no new version or broadcast loop");
Check(Call(outsider, "snapshot", room1, ("beanBalance", 1), ("playerId", a.SessionId)).GetString("code") == "doudizhu_forbidden" && Call(d, "snapshot", room1, ("beanBalance", 1)).GetString("code") == "doudizhu_forbidden" && Call(a, "snapshot", room1)["arcade"].GetInt64("version") == finalVersion && users.All(u => EventCount(u) == 0), "outsider and other room cannot change finished seat balances or trigger private events");
Call(b, "leave", room1); string replacement = Room(Call(b, "create", null, ("gameType", "doudizhu")));
Check(replacement != room1, "finished members can immediately exit and enter a new match");
ClearEvents();
var expiry = typeof(ArcadeRelay).GetMethod("Expire", BindingFlags.Instance | BindingFlags.NonPublic)!;
expiry.Invoke(relay, [DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() + 61_000]); Drain();
Check(EventCount(b) == 0 && Call(b, "snapshot")["arcade"].GetString("matchId") == replacement, "old match cleanup neither notifies nor clears replaced membership");
Check(Call(a, "snapshot", room1).GetString("code") == "stale_arcade", "finished match is reclaimed after sixty seconds");
Call(c, "join", replacement); Call(a, "join", replacement); Call(b, "start", replacement);
ClearEvents(); relay.Leave(c, "a", "disconnect"); Drain();
Check(LastEvent(a)["arcade"].GetString("phase") == "cancelled" && D(LastEvent(a)["arcade"]).GetString("reason") == "disconnect", "disconnect cancels entire active match");
Check(new[] { d,e,f,outsider }.All(u => EventCount(u) == 0), "cancellation only notifies remaining original match members");
Check(Call(c, "snapshot", replacement).GetString("code") == "doudizhu_forbidden", "departed player no longer has private snapshot permission");
Call(a, "leave", replacement); Call(b, "leave", replacement);
string blockId = Room(Call(a, "create")); ClearEvents();
Call(a, "beacon", blockId, ("beacon", new ArcadeBeacon { Scene = "Home", OwnerId = 123, Placed = true }.ToJson()));
Check(users.All(u => history[u.SessionId].Where(p => p.Command == ArcadeProtocol.Event).All(p => p.Payload["rooms"].Items.All(r => r.GetString("gameType") == "blocks"))), "blocks channel broadcasts contain only blocks directory entries");
Check(Call(a, "snapshot", blockId)["arcade"].GetString("gameType") == "blocks" && Call(a, "snapshot", blockId)["arcade"].GetInt64("maxPlayers") == 16, "omitted gameType preserves blocks protocol and capacity");
foreach (var user in users) user.Dispose();
Console.WriteLine($"Doudizhu verification: {checks}/{checks} passed");
