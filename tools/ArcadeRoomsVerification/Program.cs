using Chat.Server;
using Chat.Protocol;
using System.Reflection;

int checks = 0;
void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
var options = new ServerOptions();
var hub = new ChatHub(); hub.Rooms["a"] = new(); hub.Rooms["b"] = new();
var relay = new ArcadeRelay(options, hub);
ClientSession User(string id, string? nick = null) { var s = new ClientSession(id, nick ?? "昵称" + id); s.Channels["a"] = true; s.Channels["b"] = true; return s; }
JsonValue Call(ClientSession s, string action, string? match = null, string channel = "a", JsonValue? beacon = null, JsonValue? headId = null)
{
    var fields = new List<(string, JsonValue)> { ("channel", channel), ("action", action) };
    if (match != null) fields.Add(("matchId", match));
    if (beacon != null) fields.Add(("beacon", beacon));
    if (headId != null) fields.Add(("headId", headId));
    relay.Handle(s, JsonValue.Object(fields.ToArray())); return s.Reply;
}
JsonValue Field(JsonValue v, string name) { v.TryGetProperty(name, out var r); return r; }
string Id(JsonValue reply) => Field(reply, "arcade").GetString("matchId")!;
var a = User("a"); var b = User("b"); var c = User("c"); var d = User("d");
string ra = Id(Call(a, "create")), rb = Id(Call(b, "create"));
Check(ra != rb && Field(b.Reply, "rooms").Items.Count == 2, "same channel supports independent rooms");
var directory = Field(b.Reply, "rooms").Items.First();
Check(directory.GetBoolean("exists") == true && directory.GetString("channel") == "a" && directory.GetString("hostName")!.StartsWith("昵称") && directory.GetInt64("playerCount") == 1 && directory.GetInt64("serverNowMs") > 0, "complete channel-local directory fields");
Call(c, "snapshot"); Check(Field(c.Reply, "arcade").GetBoolean("exists") == false, "unaffiliated snapshot defaults idle");
Call(a, "snapshot"); Check(Id(a.Reply) == ra, "member snapshot defaults own room");
Call(c, "snapshot", rb); Check(Id(c.Reply) == rb, "explicit snapshot selects target without joining");
Call(a, "join", rb); Check(a.Error == "already_in_arcade", "member cannot join another room");
Call(a, "create", channel: "b"); Check(a.Error == "already_in_arcade", "membership spans channels");
Call(c, "join"); Check(c.Error == "match_id_required", "join requires beacon match identity");
Call(c, "join", ra, "b"); Check(c.Error == "stale_arcade", "cross channel target rejected");
Call(c, "join", ra); Check(c.Error == null, "targeted join succeeds");
Check(Field(Field(c.Reply, "arcade"), "players").Items.All(p => p.GetInt64("headId") == 0), "legacy create and join default portraits to zero");
Call(c, "start", rb); Check(c.Error == "not_arcade_player", "cross room mutation blocked");
Call(c, "start", ra); Check(c.Error == "not_arcade_host", "nonhost start blocked");
var beacon = new ArcadeBeacon { Scene = "Home", OwnerId = 123, Placed = true, X = 1 }.ToJson();
Call(a, "beacon", ra, beacon: beacon); Check(a.Error == null, "host beacon accepted");
Call(b, "snapshot", rb); Check(Field(Field(b.Reply, "arcade"), "beacon").Kind == JsonKind.Null, "beacon isolated from other room");
Call(c, "leave", ra); Check(Field(c.Reply, "arcade").GetBoolean("exists") == false, "leave reply clears selected room");
Call(c, "join", rb); Check(c.Error == null, "leave releases membership for another room");
relay.Leave(c, "b", "disconnect"); Call(c, "snapshot"); Check(Id(c.Reply) == rb, "unrelated channel leave preserves membership");
relay.Leave(c, "a", "disconnect"); Call(c, "snapshot"); Check(Field(c.Reply, "arcade").GetBoolean("exists") == false, "disconnect releases membership");
Call(c, "join", ra); Call(a, "leave", ra);
Call(c, "snapshot"); Check(Field(c.Reply, "arcade").GetString("hostId") == "c" && Field(Field(c.Reply, "arcade"), "beacon").Kind == JsonKind.Null, "host leave transfers authority and clears beacon");
Call(c, "leave", ra); Call(d, "snapshot", ra); Check(d.Error == "stale_arcade", "last departure deletes only its room");
Call(b, "snapshot"); Check(Id(b.Reply) == rb && Field(b.Reply, "rooms").Items.Count == 1, "other room survives deletion");
Call(d, "join", rb); Call(b, "start", rb); Check(b.Error == null, "target room starts");
Call(c, "join", rb); Check(c.Error == "arcade_not_lobby", "running room cannot add new player");
var matches = (Dictionary<string, ArcadeMatch>)typeof(ArcadeRelay).GetField("_matches", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(relay)!;
long settled = matches[rb].StartAtMs + ArcadeRules.RoundDurationMs;
var expire = typeof(ArcadeRelay).GetMethod("Expire", BindingFlags.Instance | BindingFlags.NonPublic)!;
expire.Invoke(relay, new object[] { settled }); Check(matches[rb].Phase == "podium", "timeout settles running room");
expire.Invoke(relay, new object[] { settled + ArcadeProtocol.PodiumMs + 1 });
Call(b, "create"); Check(b.Error == null, "expiry clears all remaining membership");
Check(hub.Rooms["a"].Lines.Any(l => l.Contains("\"type\":\"released\"") && l.Contains(rb)), "release event retains deleted matchId");
Call(c, "create", channel: "b"); Call(d, "snapshot");
Check(Field(d.Reply, "rooms").Items.All(x => x.GetString("channel") == "a"), "directory does not leak other channels");

// A directory increase must fit the largest existing room as well as the new room.
options.MaxLineBytes = 8000;
var many = new List<ClientSession>(); int accepted = 0;
for (int i = 0; i < 50; i++) { var s = User("large" + i); many.Add(s); Call(s, "create"); if (s.Error == "arcade_too_large") break; accepted++; }
Check(accepted > 0 && many[^1].Error == "arcade_too_large", "full directory budget rejects excessive room creation");
Call(many[^1], "snapshot"); Check(Field(many[^1].Reply, "arcade").GetBoolean("exists") == false, "failed creation leaves no membership");
Check(hub.Rooms["a"].Lines.All(l => TransferBudget.LineBytes(l) <= options.MaxLineBytes), "all emitted lines fit configured budget");
var owned = Id(Call(b, "snapshot"));
var previous = matches[owned].Beacon.ToJson(); long version = matches[owned].Version;
options.MaxLineBytes = 500;
Call(b, "beacon", owned, beacon: beacon);
Check(b.Error == "arcade_too_large" && matches[owned].Version == version && matches[owned].Beacon.ToJson() == previous, "oversize beacon rolls back state and version");
// Dense rooms exercise ranking expansion and simultaneous expiration with a full directory.
options.MaxLineBytes = 100000;
var denseHost = User("dense-host"); string dense = Id(Call(denseHost, "create", channel: "b"));
var densePlayers = new List<ClientSession>();
for (int i = 0; i < 15; i++)
{
    var p = User(new string('界', 30) + "\\\"" + i); densePlayers.Add(p);
    Call(p, "join", dense, "b"); if (p.Error != null) throw new Exception(p.Error);
}
Call(densePlayers[0], "join", dense, "b");
Check(matches[dense].Players.Count == 16, "repeat join idempotent at full capacity");
Call(d, "join", dense, "b"); Check(d.Error == "arcade_full", "room player capacity independent of room count");
Call(denseHost, "start", dense, "b");
long finish = matches[dense].StartAtMs + ArcadeRules.RoundDurationMs;
expire.Invoke(relay, new object[] { finish });
Check(matches[dense].Snapshot(finish).GetString("phase") == "podium" && Field(matches[dense].Snapshot(finish), "ranking").Items.Count == 16, "full room settles with complete ranking");
Check(hub.Rooms["b"].Lines.All(l => TransferBudget.LineBytes(l) <= options.MaxLineBytes), "multibyte full ranking and directory fit budget");
Call(densePlayers[0], "leave", dense, "b"); Call(densePlayers[0], "create", channel: "b");
Check(densePlayers[0].Error == null, "podium leave releases member immediately");
string replacement = Id(densePlayers[0].Reply);
expire.Invoke(relay, new object[] { finish + ArcadeProtocol.PodiumMs + 1 });
Call(densePlayers[0], "snapshot", channel: "b");
Check(Id(densePlayers[0].Reply) == replacement, "expiry of old room preserves replacement membership");
Call(denseHost, "create", channel: "b"); Check(denseHost.Error == null, "expiry clears original host membership");

// Portraits belong to connection-scoped players, including distinct players with identical names.
var portraitHost = User("portrait-host", "同名玩家");
var portraitGuest = User("portrait-guest", "同名玩家");
string portraitRoom = Id(Call(portraitHost, "create", channel: "b", headId: 417));
Call(portraitGuest, "join", portraitRoom, "b", headId: int.MaxValue);
var portraitPlayers = Field(Field(portraitGuest.Reply, "arcade"), "players").Items;
Check(portraitHost.Error == null && portraitGuest.Error == null && portraitPlayers.Count == 2
    && portraitPlayers.Single(p => p.GetString("id") == portraitHost.SessionId).GetInt64("headId") == 417
    && portraitPlayers.Single(p => p.GetString("id") == portraitGuest.SessionId).GetInt64("headId") == int.MaxValue,
    "same-named connections keep their own create and join portraits");
long portraitVersion = matches[portraitRoom].Version;
Call(portraitGuest, "join", portraitRoom, "b", headId: 999);
Check(portraitGuest.Error == null && matches[portraitRoom].Version == portraitVersion
    && matches[portraitRoom].Players.Single(p => p.Id == portraitGuest.SessionId).HeadId == int.MaxValue,
    "repeated join preserves original portrait and version");

var invalidPortraitUser = User("invalid-portrait");
var invalidHeads = new (JsonValue Value, string Name)[]
{
    (-1, "negative"), ((long)int.MaxValue + 1, "overflow"), (long.MaxValue, "large integer"),
    (JsonValue.Of(1.25), "fraction"), ("417", "string"), (JsonValue.True, "boolean"),
    (JsonValue.Null, "null"), (JsonValue.Array(417), "array"), (JsonValue.Object(("id", 417)), "object")
};
int portraitRoomCount = matches.Count;
foreach (var bad in invalidHeads)
{
    Call(invalidPortraitUser, "create", channel: "b", headId: bad.Value);
    Check(invalidPortraitUser.Error == "bad_arcade_head" && matches.Count == portraitRoomCount,
        "create rejects " + bad.Name + " portrait without adding a room");
    Call(invalidPortraitUser, "join", portraitRoom, "b", headId: bad.Value);
    Check(invalidPortraitUser.Error == "bad_arcade_head" && matches[portraitRoom].Players.Count == 2
        && matches[portraitRoom].Version == portraitVersion,
        "join rejects " + bad.Name + " portrait without changing players or version");
}
Call(invalidPortraitUser, "snapshot", channel: "b");
Check(Field(invalidPortraitUser.Reply, "arcade").GetBoolean("exists") == false, "invalid portrait requests leave no membership");
Call(portraitHost, "snapshot", portraitRoom, "b", headId: JsonValue.Null);
Check(portraitHost.Error == null, "non-joining actions ignore portrait metadata");
Call(portraitHost, "start", portraitRoom, "b", headId: JsonValue.Null);
long portraitFinish = matches[portraitRoom].StartAtMs + ArcadeRules.RoundDurationMs;
expire.Invoke(relay, new object[] { portraitFinish });
var portraitRanking = Field(matches[portraitRoom].Snapshot(portraitFinish), "ranking").Items;
Check(portraitHost.Error == null && portraitRanking.Count == 2
    && portraitRanking.Single(p => p.GetString("id") == portraitHost.SessionId).GetInt64("headId") == 417
    && portraitRanking.Single(p => p.GetString("id") == portraitGuest.SessionId).GetInt64("headId") == int.MaxValue,
    "settled ranking retains each player's portrait");

// Measure a zero-portrait event, then make only a longer portrait overflow its reserved budget.
var portraitBudgetOptions = new ServerOptions();
var portraitBudgetHub = new ChatHub(); portraitBudgetHub.Rooms["a"] = new();
var portraitBudgetRelay = new ArcadeRelay(portraitBudgetOptions, portraitBudgetHub);
var budgetHost = User("portrait-budget-host"); var budgetGuest = User("portrait-budget-guest");
void BudgetCall(ClientSession user, string action, string? match = null, int headId = 0)
{
    var fields = new List<(string, JsonValue)> { ("channel", "a"), ("action", action), ("headId", headId) };
    if (match != null) fields.Add(("matchId", match));
    portraitBudgetRelay.Handle(user, JsonValue.Object(fields.ToArray()));
}
int LastPortraitBudget(string type) => TransferBudget.LineBytes(portraitBudgetHub.Rooms["a"].Lines[^1]
    .Replace("\"type\":\"" + type + "\"", "\"type\":\"finished\"")) * 2 + 512;
BudgetCall(budgetHost, "create"); string budgetRoom = Id(budgetHost.Reply);
int zeroCreateBudget = LastPortraitBudget("create");
BudgetCall(budgetHost, "leave", budgetRoom);
portraitBudgetOptions.MaxLineBytes = zeroCreateBudget;
BudgetCall(budgetHost, "create", headId: int.MaxValue);
Check(budgetHost.Error == "arcade_too_large", "create preflight includes actual portrait bytes");
BudgetCall(budgetHost, "create");
Check(budgetHost.Error == null, "failed portrait creation releases room and membership for a fitting retry");
budgetRoom = Id(budgetHost.Reply);
portraitBudgetOptions.MaxLineBytes = 100000;
BudgetCall(budgetGuest, "join", budgetRoom);
int zeroJoinBudget = LastPortraitBudget("join");
BudgetCall(budgetGuest, "leave", budgetRoom);
portraitBudgetOptions.MaxLineBytes = zeroJoinBudget;
BudgetCall(budgetGuest, "join", budgetRoom, int.MaxValue);
Check(budgetGuest.Error == "arcade_too_large", "join preflight includes actual portrait bytes");
BudgetCall(budgetGuest, "join", budgetRoom);
Check(budgetGuest.Error == null && Field(Field(budgetGuest.Reply, "arcade"), "players").Items.Count == 2
    && Field(Field(budgetGuest.Reply, "arcade"), "players").Items.All(p => p.GetInt64("headId") == 0),
    "failed portrait join rolls back candidate and membership for a fitting retry");
Console.WriteLine($"{checks}/{checks} multi-room checks passed");
