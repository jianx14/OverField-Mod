using Chat.Protocol;
using Chat.Server;

// Offline production state-machine checks: no listeners, clients, service or deployment targets.
var tests = new (string Name, Action Run)[]
{
    ("beacon preserves decimal coordinates and full Int64 owner", () => {
        var b = Beacon(); Check(ArcadeBeacon.TryParse(JsonValue.Parse(b.ToJson()), out var parsed), "parse");
        Check(parsed!.OwnerId == long.MaxValue && parsed.X == 1.25 && parsed.Y == -2.5 && parsed.Yaw == 270.5, "precision");
    }),
    ("host publishes complete snapshot and version", () => {
        var m = Match(); Check(m.SetBeacon("host", Beacon(), () => true) == null, "publish");
        var s = m.Snapshot(100); Check(s["beacon"].ToJson() == Beacon().ToJson() && s.GetInt64("version") == 2, "snapshot");
    }),
    ("non-host cannot publish or mutate version", () => {
        var m = Match(); var before = m.Snapshot(100).ToJson();
        Check(m.SetBeacon("peer", Beacon(), () => true) == "not_arcade_host", "authority");
        Check(before == m.Snapshot(100).ToJson(), "mutation");
    }),
    ("invalid metadata is rejected atomically", () => {
        var m = Match(); m.SetBeacon("host", Beacon(), () => true); var before = m.Snapshot(100).ToJson();
        var valid = Beacon();
        var invalid = new List<JsonValue> { JsonValue.Null, JsonValue.Array() };
        foreach (var field in new (string, JsonValue)[] { ("scene", ""), ("scene", " bad"), ("scene", "bad\nscene"), ("scene", new string('a',129)), ("ownerId", 0), ("ownerId", -1), ("ownerId", "42"), ("ownerId", JsonValue.Of(1.5)), ("placed", "true"), ("x", JsonValue.Of(1000001.0)), ("y", JsonValue.Of(-1000001.0)), ("z", JsonValue.Parse("1e999")), ("yaw", JsonValue.Of(360.1)) })
            invalid.Add(JsonValue.Object(valid.PropertyNames.Select(k => (k, k == field.Item1 ? field.Item2 : valid[k])).ToArray()));
        foreach (string missing in valid.PropertyNames)
            invalid.Add(JsonValue.Object(valid.PropertyNames.Where(k => k != missing).Select(k => (k, valid[k])).ToArray()));
        foreach (var bad in invalid) { Check(m.SetBeacon("host", bad, () => true) == "bad_arcade_beacon", bad.ToJson()); Check(before == m.Snapshot(100).ToJson(), "mutation"); }
    }),
    ("oversize placement rolls back previous beacon and version", () => {
        var m = Match(); m.SetBeacon("host", Beacon(), () => true); var before = m.Snapshot(100).ToJson();
        Check(m.SetBeacon("host", Beacon(false), () => false) == "arcade_too_large", "budget"); Check(before == m.Snapshot(100).ToJson(), "rollback");
    }),
    ("pickup and replacement synchronize placed state", () => {
        var m = Match(); m.SetBeacon("host", Beacon(), () => true); m.SetBeacon("host", Beacon(false), () => true);
        Check(m.Snapshot(100)["beacon"].GetBoolean("placed") == false && m.Version == 3, "pickup");
        m.SetBeacon("host", Beacon(), () => true); Check(m.Snapshot(100)["beacon"].GetBoolean("placed") == true && m.Version == 4, "replace");
    }),
    ("late join keeps placement and membership is idempotent", () => {
        var m = Match(); m.SetBeacon("host", Beacon(), () => true); m.Join("peer", "Peer", 0); long version = m.Version;
        m.Join("peer", "Peer", 0); Check(m.Version == version && m.Players.Count == 2 && m.Snapshot(100)["beacon"].ToJson() == Beacon().ToJson(), "join");
    }),
    ("peer departure retains beacon; host departure clears and transfers authority", () => {
        var m = Match(); m.Join("peer", "Peer", 0); m.Join("third", "Third", 0); m.SetBeacon("host", Beacon(), () => true);
        m.Leave("third", 100, "left"); Check(m.Beacon.Kind == JsonKind.Object, "peer cleared");
        m.Leave("host", 100, "disconnected"); Check(m.HostId == "peer" && m.Beacon.Kind == JsonKind.Null, "migration");
        Check(m.SetBeacon("host", Beacon(), () => true) == "not_arcade_host", "old host"); Check(m.SetBeacon("peer", Beacon(), () => true) == null, "new host");
    }),
    ("empty lobby clears beacon", () => {
        var m = Match(); m.SetBeacon("host", Beacon(), () => true); m.Leave("host", 100, "channel_left"); Check(m.Phase == "idle" && m.Beacon.Kind == JsonKind.Null, "idle");
    }),
    ("start clears beacon and running/podium reject updates", () => {
        var m = Match(); m.Join("peer", "Peer", 0); m.SetBeacon("host", Beacon(), () => true); Check(m.Start("host", 100, 42) == null, "start");
        Check(m.Beacon.Kind == JsonKind.Null && m.SetBeacon("host", Beacon(), () => true) == "arcade_not_lobby", "running");
        m.Fall("peer", m.StartAtMs); Check(m.Phase == "podium" && m.Beacon.Kind == JsonKind.Null && m.SetBeacon("host", Beacon(), () => true) == "arcade_not_lobby", "podium");
    })
};
int failures = 0;
foreach (var test in tests) { try { test.Run(); Console.WriteLine("PASS " + test.Name); } catch(Exception e) { failures++; Console.WriteLine("FAIL " + test.Name + ": " + e.Message); } }
Console.WriteLine($"Arcade protocol offline verification: {tests.Length - failures}/{tests.Length} passed");
return failures == 0 ? 0 : 1;
static ArcadeMatch Match() => new("room", "host", "Host", 0);
static JsonValue Beacon(bool placed = true) => new ArcadeBeacon { Scene = "City_测试", OwnerId = long.MaxValue, Placed = placed, X = 1.25, Y = -2.5, Z = 3.75, Yaw = 270.5 }.ToJson();
static void Check(bool condition, string message) { if (!condition) throw new InvalidOperationException(message); }
