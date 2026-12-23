using ArcadeModule;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

var root = Path.Combine(AppContext.BaseDirectory, "DoudizhuWalletVerification-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
int tests = 0, assertions = 0;
try
{
    Run("initial grant, diagnostics, immediate persistence", InitialGrant);
    Run("54 combinations of identity, side and bid", Outcomes);
    Run("highest bid and no unsupported bomb/spring multipliers", HighestBid);
    Run("server bomb/rocket multiplier, legacy defaults and validation", Multipliers);
    Run("frozen minimum-player cap, odd caps, one bean and zero sum", SettlementCaps);
    Run("duplicate snapshots, reload, channels and collision-free keys", Idempotency);
    Run("match filter and detached diagnostics", Diagnostics);
    Run("all invalid / cancelled / spectator snapshots are inert", InvalidSnapshots);
    Run("loss cap, immediate refill and persisted refill deduplication", Refill);
    Run("two stale instances and concurrent Observe", ConcurrentInstances);
    Run("corrupt JSON and invalid ledgers are preserved and blocked", CorruptStorage);
    Run("write failure rolls back memory and deduplication, retry succeeds", WriteFailure);
    Run("read failure, missing wallet and external corruption", ReadFailure);
    Run("initial IO failure and retry, invalid paths never throw", InitialFailure);
    Run("lobby snapshots recover storage; healthy polling avoids file IO", RecoverySnapshots);
    Run("scratch purchase and redemption share the original ordered ledger", ScratchShared);
    Run("scratch replay, concurrent redemption and failed writes are safe", ScratchRecovery);
    Console.WriteLine($"PASS: {tests} groups, {assertions} assertions; temporary wallets only.");
}
finally
{
    // The exact directory is created above for this run; no user wallet is used.
    Directory.Delete(root, true);
}

void Run(string name, Action test)
{
    test();
    tests++;
    Console.WriteLine("PASS " + name);
}

void Check(bool condition, string message)
{
    assertions++;
    if (!condition) throw new InvalidOperationException(message);
}

void Equal<T>(T expected, T actual, string message) => Check(EqualityComparer<T>.Default.Equals(expected, actual),
    $"{message}: expected {expected}, got {actual}");

string FreshPath() => Path.Combine(root, Guid.NewGuid().ToString("N"), "wallet.json");
long Balance(DoudizhuWallet wallet) => wallet.Diagnostics()["balance"]!.Value<long>();
JObject Last(DoudizhuWallet wallet, string match = "") => (JObject)wallet.Diagnostics(match)["lastSettlement"]!;
int LedgerCount(string path) => ((JArray)JObject.Parse(File.ReadAllText(path))["settlements"]!).Count;
void Healthy(DoudizhuWallet wallet) => Equal("", wallet.Diagnostics()["error"]!.Value<string>(), "wallet error");

void ScratchShared()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    wallet.Observe(State("before-scratch"), "a");
    Equal(10600L, Balance(wallet), "legacy settlement before buying");
    Equal(1, LedgerCount(path), "original version-one format");
    Equal(DoudizhuWallet.ScratchResult.Success, wallet.BuyScratch(), "buy one ticket");
    string id = wallet.ScratchStatus().TicketId!;
    Equal(10500L, Balance(wallet), "purchase debited once");
    var restarted = new DoudizhuWallet(path);
    Equal(id, restarted.ScratchStatus().TicketId, "restart retains the exact ticket");
    Equal(DoudizhuWallet.ScratchResult.TicketPending, restarted.BuyScratch(), "pending ticket cannot be replaced");
    restarted.Observe(State("before-scratch"), "a");
    Equal(10500L, Balance(restarted), "previous settlement is still deduplicated");
    restarted.Observe(State("after-scratch", winner: "farmers"), "a");
    Equal(9900L, Balance(restarted), "斗地主 uses the post-purchase balance");
    var journal = JObject.Parse(File.ReadAllText(path));
    Equal(2, journal["version"]!.Value<int>(), "shared format version");
    int roll = journal["transactions"]![1]!["roll"]!.Value<int>();
    int expected = new DoudizhuWallet.ScratchTicket(id, roll).Prize;
    Equal(DoudizhuWallet.ScratchResult.Success, wallet.ClaimScratch(id, out int prize), "claim rereads latest shared balance");
    Equal(expected, prize, "prize uses saved roll");
    var final = new DoudizhuWallet(path);
    Healthy(final);
    Equal(9900L + prize, Balance(final), "balance reconciles after reopening");
    Equal("after-scratch", Last(final)["matchId"]!.Value<string>(), "last 斗地主 settlement remains separate");
    Equal(DoudizhuWallet.ScratchResult.TicketChanged, final.ClaimScratch(id, out _), "repeated claim leaves balance alone");
    Check(!DoudizhuWallet.CanBuyScratch(100) && DoudizhuWallet.CanBuyScratch(101), "purchase preserves eligibility to start 斗地主");
    foreach (var (boundary, payout) in new[] { (0,0), (5499,0), (5500,100), (8499,100), (8500,250), (9699,250), (9700,800), (9949,800), (9950,2000), (9999,2000) })
        Equal(payout, new DoudizhuWallet.ScratchTicket(id, boundary).Prize, "payout boundary " + boundary);
}

void ScratchRecovery()
{
    string path = FreshPath();
    var one = new DoudizhuWallet(path);
    var two = new DoudizhuWallet(path);
    // Deny replacement while allowing reads, just as another reader might on Windows.
    if (OperatingSystem.IsWindows())
    {
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Equal(DoudizhuWallet.ScratchResult.Unavailable, one.BuyScratch(), "failed purchase is reported");
            Equal(10000L, Balance(one), "failed purchase does not debit memory");
            Check(one.ScratchStatus().TicketId == null, "failed purchase has no ticket");
        }
    }
    Equal(DoudizhuWallet.ScratchResult.Success, one.BuyScratch(), "retry purchase");
    string id = one.ScratchStatus().TicketId!;
    if (OperatingSystem.IsWindows())
    {
        using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Equal(DoudizhuWallet.ScratchResult.Unavailable, two.ClaimScratch(id, out _), "failed claim is reported");
            Equal(9900L, Balance(two), "failed claim does not credit memory");
            Equal(id, two.ScratchStatus().TicketId, "failed claim keeps the ticket");
        }
    }
    var outcomes = Task.WhenAll(Task.Run(() => one.ClaimScratch(id, out _)), Task.Run(() => two.ClaimScratch(id, out _))).Result;
    Equal(1, outcomes.Count(result => result == DoudizhuWallet.ScratchResult.Success), "one successful claim under concurrency");
    Equal(1, outcomes.Count(result => result == DoudizhuWallet.ScratchResult.TicketChanged), "one rejection under concurrency");

    var saved = JObject.Parse(File.ReadAllText(path));
    saved["transactions"]![1]!["id"] = Guid.NewGuid().ToString("N");
    string broken = saved.ToString();
    File.WriteAllText(path, broken);
    var corrupt = new DoudizhuWallet(path);
    Equal(DoudizhuWallet.ScratchResult.Unavailable, corrupt.BuyScratch(), "mismatched claim fails closed");
    Equal(broken, File.ReadAllText(path), "invalid journal preserved");
}

JObject State(string match = "match", string landlord = "a", string winner = "landlord", int bid = 3, string channel = "room") => new()
{
    ["exists"] = true, ["gameType"] = "doudizhu", ["phase"] = "finished", ["channel"] = channel, ["matchId"] = match,
    ["players"] = new JArray(new JObject { ["id"] = "a" }, new JObject { ["id"] = "b" }, new JObject { ["id"] = "c" }),
    ["ddz"] = new JObject
    {
        ["reason"] = "empty_hand", ["landlordId"] = landlord, ["winnerSide"] = winner,
        ["settlementCap"] = 10000,
        ["bids"] = new JArray(new JObject { ["id"] = landlord, ["value"] = bid })
    }
};

void InitialGrant()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    Healthy(wallet);
    Equal(10000L, Balance(wallet), "initial balance");
    var info = wallet.Diagnostics();
    Equal(10000L, info["initialGrant"]!.Value<long>(), "grant");
    Equal(100L, info["baseScore"]!.Value<long>(), "base score");
    Equal(10000L, info["refillAmount"]!.Value<long>(), "refill amount");
    Equal(Path.GetFullPath(path), info["storagePath"]!.Value<string>(), "path");
    Equal(false, info["multiProcessSupported"]!.Value<bool>(), "multi-process contract");
    Equal(JTokenType.Null, info["lastSettlement"]!.Type, "initial settlement");
    Check(File.Exists(path), "constructor persists immediately");
    Equal(0, LedgerCount(path), "empty ledger");
    Equal(10000L, Balance(new DoudizhuWallet(path)), "persisted initial balance");
}

void Outcomes()
{
    foreach (string self in new[] { "a", "b", "c" })
    foreach (string landlord in new[] { "a", "b", "c" })
    foreach (string winner in new[] { "landlord", "farmers" })
    foreach (int bid in new[] { 1, 2, 3 })
    {
        string path = FreshPath();
        var wallet = new DoudizhuWallet(path);
        wallet.Observe(State(landlord: landlord, winner: winner, bid: bid), self);
        bool isLandlord = self == landlord, won = isLandlord == (winner == "landlord");
        long delta = 100 * bid * (isLandlord ? 2 : 1) * (won ? 1 : -1);
        Equal(10000 + delta, Balance(wallet), "role/side/bid balance");
        var last = Last(wallet);
        Equal(delta, last["delta"]!.Value<long>(), "role delta");
        Equal(0L, last["refill"]!.Value<long>(), "no refill");
        Equal(bid, last["bid"]!.Value<int>(), "bid");
        Equal(isLandlord, last["landlord"]!.Value<bool>(), "landlord role");
        Equal(won, last["won"]!.Value<bool>(), "won role");
        Equal(Balance(wallet), last["balance"]!.Value<long>(), "settlement balance");
        Healthy(wallet);
        Equal(1, LedgerCount(path), "one transaction");
        Equal(Balance(wallet), Balance(new DoudizhuWallet(path)), "reconstructed balance");
    }
}

void HighestBid()
{
    var wallet = new DoudizhuWallet(FreshPath());
    var state = State();
    state["ddz"]!["bids"] = new JArray(new JObject { ["id"] = "a", ["value"] = 0 },
        new JObject { ["id"] = "b", ["value"] = 1 }, new JObject { ["id"] = "c", ["value"] = 2 });
    state["ddz"]!["bombs"] = 100;
    state["ddz"]!["spring"] = true;
    wallet.Observe(state, "a");
    Equal(10400L, Balance(wallet), "max bid only; no phantom multiplier");
    Equal(2, Last(wallet)["bid"]!.Value<int>(), "highest positive bid");
}

void Idempotency()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    var first = State(channel: "ROOM");
    wallet.Observe(first, "a");
    string committed = File.ReadAllText(path);
    for (int i = 0; i < 10; i++) wallet.Observe(first, "a");
    Equal(committed, File.ReadAllText(path), "duplicates do not rewrite");
    first["channel"] = "room";
    first["ddz"]!["winnerSide"] = "farmers";
    wallet.Observe(first, "a");
    Equal(10600L, Balance(wallet), "corrected duplicate cannot settle again");
    wallet = new DoudizhuWallet(path);
    wallet.Observe(first, "b");
    Equal(10600L, Balance(wallet), "recreated instance, changed identity still deduplicates");
    wallet.Observe(State(channel: "other"), "a");
    Equal(11200L, Balance(wallet), "same match in another channel settles");
    wallet.Observe(State(match: "new"), "a");
    Equal(11800L, Balance(wallet), "new match settles");
    wallet.Observe(State(match: "b|c", channel: "a"), "a");
    wallet.Observe(State(match: "c", channel: "a|b"), "a");
    Equal(13000L, Balance(wallet), "keys do not collide at separators");
    Equal(5, LedgerCount(path), "unique games only");
    Healthy(wallet);
    wallet.Observe(State(match: "2026-12-14T10:00:00Z", channel: "2026-12-15T10:00:00Z"), "a");
    var dates = new DoudizhuWallet(path);
    Equal(13600L, Balance(dates), "date-shaped identifiers remain strings on reload");
    Healthy(dates);
}

void Multipliers()
{
    foreach (int bombs in new[] { 0, 1, 2, 14 })
    foreach (string self in new[] { "a", "b", "c" })
    foreach (string winner in new[] { "landlord", "farmers" })
    {
        string path = FreshPath();
        var wallet = new DoudizhuWallet(path);
        var state = State(winner: winner);
        state["ddz"]!["bombCount"] = bombs;
        state["ddz"]!["multiplier"] = 1 << bombs;
        bool won = (self == "a") == (winner == "landlord");
        long stake = Math.Min(300L * (1 << bombs), 5000L) * (self == "a" ? 2 : 1);
        long delta = won ? stake : -Math.Min(10000L, stake);
        long refill = 10000 + delta == 0 ? 10000 : 0;
        wallet.Observe(state, self);
        Equal(10000 + delta + refill, Balance(wallet), "multiplied balance");
        Equal(delta, Last(wallet)["delta"]!.Value<long>(), "actual multiplied delta");
        Equal(refill, Last(wallet)["refill"]!.Value<long>(), "multiplier exhaustion refill");
        Equal(bombs, Last(wallet)["bombCount"]!.Value<int>(), "stored bomb count");
        Equal(1 << bombs, Last(wallet)["multiplier"]!.Value<int>(), "stored multiplier");
        var reloaded = new DoudizhuWallet(path);
        reloaded.Observe(state, self);
        Equal(Balance(wallet), Balance(reloaded), "multiplier persists and deduplicates");
        Equal(1, LedgerCount(path), "multiplier and refill single commit");
        Healthy(reloaded);
    }
    // A rocket has the same authoritative count and factor as one ordinary bomb.
    var rocket = new DoudizhuWallet(FreshPath());
    var rocketState = State();
    rocketState["ddz"]!["bombCount"] = 1;
    rocketState["ddz"]!["multiplier"] = 2;
    rocketState["ddz"]!["lastKind"] = "rocket";
    rocket.Observe(rocketState, "a");
    Equal(11200L, Balance(rocket), "rocket equals one bomb");

    var invalidPairs = new (JToken? Bombs, JToken? Multiple)[]
    {
        (null, 2), (1, null), (-1, 1), (15, 32768), (1, 1), (1, 4),
        (0, 0), (0, -1), (1, 2.0), (1.0, 2), ("1", 2), (1, "2"),
        (long.MaxValue, long.MaxValue), (JValue.CreateNull(), 1), (0, JValue.CreateNull())
    };
    foreach (var pair in invalidPairs)
    {
        string path = FreshPath();
        var wallet = new DoudizhuWallet(path);
        var state = State();
        if (pair.Bombs != null) state["ddz"]!["bombCount"] = pair.Bombs;
        if (pair.Multiple != null) state["ddz"]!["multiplier"] = pair.Multiple;
        wallet.Observe(state, "a");
        Equal(10000L, Balance(wallet), "invalid multiplier pair ignored");
        Equal(0, LedgerCount(path), "invalid multiplier cannot consume match");
        Healthy(wallet);
    }
    var legacy = new DoudizhuWallet(FreshPath());
    legacy.Observe(State(), "a");
    Equal(1, Last(legacy)["multiplier"]!.Value<int>(), "legacy protocol factor");
    Equal(0, Last(legacy)["bombCount"]!.Value<int>(), "legacy protocol bombs");
    // Previously persisted unmultiplied ledger format also remains readable.
    string oldPath = FreshPath();
    var old = new DoudizhuWallet(oldPath);
    old.Observe(State(), "a");
    var oldDocument = JObject.Parse(File.ReadAllText(oldPath));
    ((JObject)oldDocument["settlements"]![0]!).Remove("bombCount");
    ((JObject)oldDocument["settlements"]![0]!).Remove("multiplier");
    File.WriteAllText(oldPath, oldDocument.ToString(Formatting.None));
    var upgraded = new DoudizhuWallet(oldPath);
    upgraded.Observe(State(), "a");
    Equal(10600L, Balance(upgraded), "legacy ledger remains deduplicated");
    Healthy(upgraded);
}

void Diagnostics()
{
    var wallet = new DoudizhuWallet(FreshPath());
    wallet.Observe(State(match: "old"), "a");
    Equal(JTokenType.Null, wallet.Diagnostics("new")["lastSettlement"]!.Type, "old result filtered from new match");
    Equal("old", Last(wallet, "old")["matchId"]!.Value<string>(), "matching result");
    var detached = wallet.Diagnostics();
    detached["balance"] = 0;
    detached["lastSettlement"]!["delta"] = 99999;
    Equal(10600L, Balance(wallet), "diagnostics cannot mutate wallet");
    Equal(600L, Last(wallet)["delta"]!.Value<long>(), "diagnostics cannot mutate settlement");
    wallet.Observe(State(match: "new", winner: "farmers"), "a");
    Equal(JTokenType.Null, wallet.Diagnostics("old")["lastSettlement"]!.Type, "only latest settlement returned");
}

void SettlementCaps()
{
    foreach (long cap in new[] { 1L, 2L, 999L, 1000L, 1001L, 10000L, long.MaxValue })
    foreach (string winner in new[] { "landlord", "farmers" })
    {
        long sum = 0;
        foreach (string self in new[] { "a", "b", "c" })
        {
            string path = FreshPath();
            var wallet = new DoudizhuWallet(path);
            var state = State(winner: winner);
            state["ddz"]!["settlementCap"] = cap;
            state["ddz"]!["bombCount"] = 14;
            state["ddz"]!["multiplier"] = 16384;
            wallet.Observe(state, self);
            bool won = (self == "a") == (winner == "landlord");
            long stake = Math.Min(300L * 16384, cap / 2) * (self == "a" ? 2 : 1);
            long expectedDelta = won ? stake : -Math.Min(stake, 10000L);
            Equal(expectedDelta, Last(wallet)["delta"]!.Value<long>(), "minimum balance limits high multipliers");
            Equal(cap, Last(wallet)["settlementCap"]!.Value<long>(), "frozen cap persisted");
            Check(Math.Abs(expectedDelta) <= cap, "individual net win/loss <= minimum beans");
            sum += expectedDelta;
            var reloaded = new DoudizhuWallet(path);
            reloaded.Observe(state, self);
            Equal(Balance(wallet), Balance(reloaded), "capped outcome and refill are idempotent");
            Healthy(reloaded);
        }
        // With consistent opening beans the server cap does not exceed this wallet's
        // starting 10000. Larger synthetic caps exercise the separate local loss cap.
        if (cap <= 10000) Equal(0L, sum, "three roles remain zero sum before refill");
    }
    foreach (JToken? cap in new JToken?[] { null, 0, -1, 1000.0, "1000", JValue.CreateNull() })
    {
        string path = FreshPath();
        var wallet = new DoudizhuWallet(path);
        var state = State();
        if (cap == null) ((JObject)state["ddz"]!).Remove("settlementCap");
        else state["ddz"]!["settlementCap"] = cap;
        wallet.Observe(state, "a");
        Equal(10000L, Balance(wallet), "missing/invalid server cap cannot settle");
        Equal(0, LedgerCount(path), "invalid cap cannot consume match");
        Healthy(wallet);
    }
}

void InvalidSnapshots()
{
    var mutations = new (string Name, Action<JObject> Edit)[]
    {
        ("missing exists", s => s.Remove("exists")), ("false exists", s => s["exists"] = false),
        ("string exists", s => s["exists"] = "true"), ("other game", s => s["gameType"] = "gomoku"),
        ("missing game", s => s.Remove("gameType")), ("cancelled", s => s["phase"] = "cancelled"),
        ("playing", s => s["phase"] = "playing"), ("lobby", s => s["phase"] = "lobby"),
        ("bidding", s => s["phase"] = "bidding"), ("missing phase", s => s.Remove("phase")),
        ("disconnect", s => s["ddz"]!["reason"] = "disconnect"),
        ("timeout", s => s["ddz"]!["reason"] = "timeout"),
        ("leave", s => s["ddz"]!["reason"] = "player_left"),
        ("missing reason", s => ((JObject)s["ddz"]!).Remove("reason")),
        ("missing ddz", s => s.Remove("ddz")), ("invalid ddz", s => s["ddz"] = new JArray()),
        ("no landlord", s => s["ddz"]!["landlordId"] = ""),
        ("outsider landlord", s => s["ddz"]!["landlordId"] = "spectator"),
        ("bad winner", s => s["ddz"]!["winnerSide"] = "a"),
        ("no winner", s => ((JObject)s["ddz"]!).Remove("winnerSide")),
        ("missing players", s => s.Remove("players")), ("too few", s => ((JArray)s["players"]!).RemoveAt(2)),
        ("too many", s => ((JArray)s["players"]!).Add(new JObject { ["id"] = "d" })),
        ("duplicate player", s => s["players"]![2]!["id"] = "a"),
        ("empty player", s => s["players"]![2]!["id"] = " "),
        ("numeric player", s => s["players"]![2]!["id"] = 7),
        ("non-object player", s => s["players"]![2] = "c"),
        ("no match", s => s.Remove("matchId")), ("empty match", s => s["matchId"] = " "),
        ("no channel", s => s.Remove("channel")), ("empty channel", s => s["channel"] = ""),
        ("no bids", s => ((JObject)s["ddz"]!).Remove("bids")),
        ("empty bids", s => s["ddz"]!["bids"] = new JArray()),
        ("zero bid", s => s["ddz"]!["bids"]![0]!["value"] = 0),
        ("negative bid", s => s["ddz"]!["bids"]![0]!["value"] = -1),
        ("too high bid", s => s["ddz"]!["bids"]![0]!["value"] = 4),
        ("fractional bid", s => s["ddz"]!["bids"]![0]!["value"] = 1.5),
        ("string bid", s => s["ddz"]!["bids"]![0]!["value"] = "3"),
        ("outside bidder", s => s["ddz"]!["bids"]![0]!["id"] = "spectator"),
        ("duplicate bidder", s => ((JArray)s["ddz"]!["bids"]!).Add(s["ddz"]!["bids"]![0]!.DeepClone())),
        ("non-object bid", s => s["ddz"]!["bids"]![0] = 3)
    };
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    string before = File.ReadAllText(path);
    foreach (var mutation in mutations)
    {
        var snapshot = State();
        mutation.Edit(snapshot);
        wallet.Observe(snapshot, "a");
        Equal(10000L, Balance(wallet), "ignored " + mutation.Name);
        Equal(before, File.ReadAllText(path), "no disk change for " + mutation.Name);
        Healthy(wallet);
    }
    wallet.Observe(null, "a");
    wallet.Observe(new JObject(), "a");
    wallet.Observe(State(), "spectator");
    wallet.Observe(State(), "");
    wallet.Observe(State(), null!);
    Equal(before, File.ReadAllText(path), "null / spectator / empty self ignored");
    wallet.Observe(State(), "a");
    Equal(10600L, Balance(wallet), "invalid snapshots did not consume dedup key");
}

void Refill()
{
    foreach (string self in new[] { "a", "b" })
    {
        string path = FreshPath();
        var wallet = new DoudizhuWallet(path);
        bool landlord = self == "a";
        int stake = landlord ? 600 : 300;
        int wholeLosses = 10000 / stake;
        for (int i = 0; i < wholeLosses; i++)
            wallet.Observe(State(match: "loss-" + i, winner: landlord ? "farmers" : "landlord"), self);
        Equal(10000L % stake, Balance(wallet), "pre-exhaustion balance");
        var final = State(match: "exhausted", winner: landlord ? "farmers" : "landlord");
        wallet.Observe(final, self);
        Equal(-(10000L % stake), Last(wallet)["delta"]!.Value<long>(), "actual capped loss");
        Equal(10000L, Last(wallet)["refill"]!.Value<long>(), "immediate refill");
        Equal(10000L, Balance(wallet), "post-refill balance");
        var reloaded = new DoudizhuWallet(path);
        reloaded.Observe(final, self);
        Equal(10000L, Balance(reloaded), "refill cannot repeat after reload");
        Equal(wholeLosses + 1, LedgerCount(path), "refill and dedup commit together");
        Healthy(reloaded);
    }
    // Also exhaust exactly, without the capped partial loss case.
    var exact = new DoudizhuWallet(FreshPath());
    for (int i = 0; i < 50; i++) exact.Observe(State(match: "exact-" + i, winner: "farmers", bid: 1), "a");
    Equal(-200L, Last(exact)["delta"]!.Value<long>(), "exact final loss");
    Equal(10000L, Last(exact)["refill"]!.Value<long>(), "exact zero refills");
}

void ConcurrentInstances()
{
    string path = FreshPath();
    var first = new DoudizhuWallet(path);
    var stale = new DoudizhuWallet(path);
    first.Observe(State(match: "first", bid: 1), "a");
    stale.Observe(State(match: "second", bid: 1), "a");
    Equal(10400L, Balance(stale), "stale instance rereads before write");
    first.Observe(State(match: "second", bid: 1), "a");
    Equal(10400L, Balance(first), "duplicate refreshes stale balance");
    Parallel.For(0, 80, i => (i % 2 == 0 ? first : stale).Observe(State(match: "parallel-" + (i / 2), bid: 1), "a"));
    var reload = new DoudizhuWallet(path);
    Equal(18400L, Balance(reload), "parallel duplicate observations serialize");
    Equal(42, LedgerCount(path), "no dropped or duplicate transactions");
    Healthy(first);
    Healthy(stale);
    Healthy(reload);
}

void CorruptStorage()
{
    string seedPath = FreshPath();
    var seed = new DoudizhuWallet(seedPath);
    seed.Observe(State(), "a");
    var valid = JObject.Parse(File.ReadAllText(seedPath));
    var corruptions = new List<string> { "", "{partial", "null", "[]", "{}", valid.ToString(Formatting.None) + " {}",
        "{\"version\":1,\"version\":1,\"balance\":10000,\"settlements\":[]}" };
    foreach (Action<JObject> mutate in new Action<JObject>[]
    {
        s => s["version"] = 2, s => s["balance"] = "10600", s => s["balance"] = 0,
        s => s["balance"] = 10000, s => s.Remove("settlements"), s => s["settlements"] = new JObject(),
        s => s["settlements"]![0]!["delta"] = 1, s => s["settlements"]![0]!["refill"] = 10000,
        s => s["settlements"]![0]!["multiplier"] = 2,
        s => s["settlements"]![0]!["settlementCap"] = 0,
        s => ((JObject)s["settlements"]![0]!).Remove("matchId"),
        s => ((JArray)s["settlements"]!).Add(s["settlements"]![0]!.DeepClone())
    })
    {
        var clone = (JObject)valid.DeepClone();
        mutate(clone);
        corruptions.Add(clone.ToString(Formatting.None));
    }
    foreach (string corrupt in corruptions)
    {
        string path = FreshPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, corrupt);
        var wallet = new DoudizhuWallet(path);
        Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "corruption has an error");
        Equal(0L, Balance(wallet), "no invented balance for damaged wallet");
        wallet.Observe(State(match: "new"), "a");
        Equal(corrupt, File.ReadAllText(path), "damaged file preserved byte-for-byte");
        Equal(0L, Balance(wallet), "corruption cannot grant/reset beans");
        Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "settlement remains blocked");
        File.Delete(path);
        wallet.Observe(State(match: "new"), "a");
        Check(!File.Exists(path), "removing damaged file does not reset same instance");
    }
}

void WriteFailure()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    string before = File.ReadAllText(path);
    var state = State();
    // Read sharing allows revalidation, but no delete sharing blocks File.Replace
    // on Windows. This exercises failure after the candidate has been calculated.
    using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
    {
        wallet.Observe(state, "a");
        Equal(10000L, Balance(wallet), "failed write leaves memory unchanged");
        Equal(JTokenType.Null, wallet.Diagnostics()["lastSettlement"]!.Type, "no phantom settlement");
        Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "failed write error");
        Equal(before, File.ReadAllText(path), "failed replacement preserves previous document");
        Equal(1, Directory.GetFiles(Path.GetDirectoryName(path)!).Length, "temp cleaned after failure");
    }
    wallet.Observe(state, "a");
    Equal(10600L, Balance(wallet), "same outcome retries successfully");
    Equal(1, LedgerCount(path), "failure did not consume unique game");
    Healthy(wallet);
    wallet.Observe(state, "a");
    Equal(10600L, Balance(wallet), "successful retry is deduplicated");
}

void ReadFailure()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    string original = File.ReadAllText(path);
    using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        wallet.Observe(State(), "a");
        Equal(10000L, Balance(wallet), "read error leaves balance alone");
        Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "read error visible");
    }
    File.WriteAllText(path, "broken");
    wallet.Observe(State(), "a");
    Equal(10000L, Balance(wallet), "external corruption keeps prior memory");
    Equal("broken", File.ReadAllText(path), "external corruption preserved");
    File.Delete(path);
    wallet.Observe(State(), "a");
    Check(!File.Exists(path), "missing known file cannot mint replacement grant");
    Equal(10000L, Balance(wallet), "missing file keeps prior memory");
    File.WriteAllText(path, original);
    var lobby = State();
    lobby["phase"] = "lobby";
    wallet.Observe(lobby, "a");
    Equal(10000L, Balance(wallet), "lobby retry reads repaired storage without settlement");
    Healthy(wallet);
    wallet.Observe(State(), "a");
    Equal(10600L, Balance(wallet), "externally repaired file can retry");
    Healthy(wallet);
}

void InitialFailure()
{
    string parent = Path.Combine(root, "blocked-parent");
    File.WriteAllText(parent, "not a directory");
    string path = Path.Combine(parent, "wallet.json");
    var wallet = new DoudizhuWallet(path);
    Equal(0L, Balance(wallet), "failed initial commit grants nothing");
    Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "initial IO error visible");
    File.Delete(parent);
    Directory.CreateDirectory(parent);
    var lobby = State();
    lobby["phase"] = "lobby";
    wallet.Observe(lobby, "a");
    Equal(10000L, Balance(wallet), "lobby retry recovers initial grant");
    Equal(0, LedgerCount(path), "lobby recovery does not settle");
    Healthy(wallet);
    wallet.Observe(State(), "a");
    Equal(10600L, Balance(wallet), "initial failure can retry");
    Healthy(wallet);
    foreach (string invalid in new[] { "", " ", "\0" })
    {
        var bad = new DoudizhuWallet(invalid);
        bad.Observe(State(), "a");
        Check(bad.Diagnostics()["error"]!.Value<string>()!.Length > 0, "invalid path reported without throwing");
    }
    var directoryWallet = new DoudizhuWallet(root);
    directoryWallet.Observe(State(), "a");
    Check(directoryWallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "directory path cannot become a wallet");
}

void RecoverySnapshots()
{
    string path = FreshPath();
    var wallet = new DoudizhuWallet(path);
    var lobby = State();
    lobby["phase"] = "lobby";
    using (var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
    {
        for (int i = 0; i < 5; i++) wallet.Observe(lobby, "a");
        wallet.Observe(null, "a");
        Healthy(wallet); // If polling attempted a read, sharing would fail.
        Equal(10000L, Balance(wallet), "healthy lobby polling does not access disk");
        wallet.Observe(State(), "a");
        Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "finished snapshot still attempts IO");
    }
    wallet.Observe(lobby, "a");
    Healthy(wallet);
    Equal(10000L, Balance(wallet), "non-finished retry recovers read error without settling");
    File.WriteAllText(path, "corrupted");
    wallet.Observe(State(), "a");
    wallet.Observe(lobby, "a");
    Equal("corrupted", File.ReadAllText(path), "lobby recovery never overwrites corruption");
    Check(wallet.Diagnostics()["error"]!.Value<string>()!.Length > 0, "corruption continues to block lobby recovery");
}
