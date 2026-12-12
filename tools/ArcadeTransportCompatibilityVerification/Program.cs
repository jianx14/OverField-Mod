using System.Reflection;
using Chat.Protocol;
using Logic.Network.Transport;

int checks = 0;
void Check(bool passed, string name) { if (!passed) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
Check(typeof(JsonValue).Assembly.GetType("Chat.Protocol.ArcadeBeacon") == null, "legacy host does not contain beacon type");
Check(typeof(ArcadeBeacon).Assembly == typeof(ChatClient).Assembly, "beacon ships with collectible transport");
Check(typeof(ArcadeSnapshot).GetProperty("Beacon")!.PropertyType == typeof(ArcadeBeacon), "snapshot binds transport beacon");

using var client = new ChatClient();
var handleLine = typeof(ChatClient).GetMethod("HandleLine", BindingFlags.NonPublic | BindingFlags.Instance)!;
var snapshots = new List<ArcadeSnapshot>();
var raw = new List<(string command, string json)>();
client.ArcadeChanged += snapshots.Add;
client.RawNotification += (command, json) => raw.Add((command, json));
void Receive(string state) => handleLine.Invoke(client, new object[] { "ARCADE_EVENT {\"type\":\"beacon\",\"arcade\":" + state + "}" });
const long owner = 9007199254740993;
var beacon = new ArcadeBeacon { Scene = "Home_Day_001_Modify", OwnerId = owner, Placed = true, X = 1.25, Y = 2, Z = -3, Yaw = 90 };
var metadata = beacon.ToJson().ToJson();
for (int i = 0; i < 10; i++) Receive("{\"exists\":true,\"channel\":\"1000037\",\"beacon\":" + metadata + "}");
Check(snapshots.Count == 10, "repeated beacon events parse without loader exceptions");
Check(snapshots[9].Beacon?.OwnerId == owner && snapshots[9].Beacon?.Placed == true, "Int64 beacon placement preserved");
Check(raw.Count == 10 && raw[9].command == "ARCADE_EVENT" && JsonValue.Parse(raw[9].json).GetString("type") == "beacon", "facade raw JSON notification preserved");
Receive("{\"exists\":true}");
Check(snapshots[^1].Beacon == null, "older server state without beacon accepted");
Receive("{\"beacon\":null}");
Check(snapshots[^1].Beacon == null, "cleared beacon accepted");
Receive("{\"beacon\":{\"scene\":\"bad\",\"ownerId\":0}}");
Check(snapshots[^1].Beacon == null, "invalid beacon does not break receive path");
Receive("{\"beacon\":" + metadata + "}");
Check(snapshots[^1].Beacon?.X == 1.25, "valid event still works after invalid metadata");
Check(typeof(ArcadeBeacon).GetMethod("ToJson")!.ReturnType == typeof(JsonValue), "wire JSON identity remains host-owned");
Console.WriteLine($"{checks}/{checks} compatibility checks passed");
