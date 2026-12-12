using System.Collections.Concurrent;
using System.Reflection;
using ArcadeModule;
using Chat.Client;
using mod;
using Newtonsoft.Json.Linq;
using UnityEngine;

var tests = new (string Name, Action Run)[]
{
    ("foreign room event only updates directory", () => {
        using var f = new Fixture(); f.Push(Snapshot()); int count=f.UI.ApplyCount;
        var other=Snapshot(match:"other",stamp:12000); other["players"]=new JArray(new JObject { ["id"]="someone" });
        f.Client.NotifyEnvelope(new JObject { ["arcade"]=other,["rooms"]=new JArray(other),["serverNowMs"]=12000 }); f.Runtime.Update();
        Check(f.UI.ApplyCount==count && (string?)f.UI.State?["matchId"]=="match", "foreign room replaced member room");
        Check(f.UI.Rooms.Count==1 && (string?)f.UI.Rooms[0]["matchId"]=="other", "directory not forwarded");
        f.Client.NotifyEnvelope(new JObject { ["arcade"]=other,["rooms"]=new JArray(),["serverNowMs"]=11000 }); f.Runtime.Update();
        Check(f.UI.Rooms.Count==1,"stale directory replaced new directory");
    }),
    ("scene change clears directory and invalidates queued event", () => {
        using var f=new Fixture(); var s=Snapshot(); f.Client.NotifyEnvelope(new JObject { ["arcade"]=s,["rooms"]=new JArray(s),["serverNowMs"]=10000 }); f.Runtime.Update();
        f.Client.NotifyEnvelope(new JObject { ["arcade"]=s,["rooms"]=new JArray(s),["serverNowMs"]=11000 });
        UnityEngine.SceneManagement.SceneManager.Handle=2; f.Runtime.Update();
        Check(f.UI.Rooms.Count==0 && f.UI.State==null,"scene reset restored queued directory/state");
    }),
    ("UI selected room snapshot carries explicit matchId", () => {
        using var f=new Fixture(); f.Client.Requests[0].Reply(new JObject { ["exists"]=false,["phase"]="idle",["channel"]="Room",["serverNowMs"]=10000 }); f.WaitForQueue(); f.Runtime.Update();
        f.UI.RoomSelected!("chosen");
        Check((string?)f.Client.Requests.Last().Fields["matchId"]=="chosen" && (string?)f.Client.Requests.Last().Fields["action"]=="snapshot", "UI selection not routed");
    }),
    ("mutating request without room never reaches transport", () => {
        using var f=new Fixture(); f.Client.Requests[0].Reply(new JObject { ["exists"]=false,["phase"]="idle",["channel"]="Room",["serverNowMs"]=10000 }); f.WaitForQueue(); f.Runtime.Update(); int before=f.Client.Requests.Count;
        f.UI.LeaveRequested!(); Check(f.Client.Requests.Count==before,"missing matchId mutation sent");
        f.UI.JoinRequestedMatch!("target"); Check((string?)f.Client.Requests.Last().Fields["matchId"]=="target", "remote join not addressed");
    }),
    ("beacon View opens only the selected member panel", () => {
        using var f = new Fixture(); f.Push(Snapshot());
        typeof(ArcadeRuntime).GetMethod("ViewRoom", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Runtime, new object[] { "other" });
        Check(f.UI.OpenCount == 0, "wrong beacon opened room");
        typeof(ArcadeRuntime).GetMethod("ViewRoom", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(f.Runtime, new object[] { "match" });
        Check(f.UI.OpenCount == 1 && f.UI.MembersOnly, "View opened room browser behind member panel");
    }),
    ("join sends local avatar with explicit match identity", () => {
        using var f = new Fixture(); f.Client.Requests[0].Reply(new JObject { ["exists"]=false,["phase"]="idle",["channel"]="Room",["serverNowMs"]=10000 }); f.WaitForQueue(); f.Runtime.Update();
        f.UI.JoinRequestedMatch!("target"); var request=f.Client.Requests.Last();
        Check((int?)request.Fields["headId"] == NativeArcadeUI.LocalHeadId && (string?)request.Fields["matchId"]=="target", "avatar or match missing from join");
        var snapshot=Snapshot(match:"target",stamp:11000); request.Reply(snapshot); f.WaitForQueue(); f.Runtime.Update();
        Check(f.UI.OpenCount == 1 && f.UI.MembersOnly, "joined room opened two UI sections");
    }),
    ("channel accepts different casing", () => { using var f = new Fixture(); f.Push(Snapshot("rOoM")); Check(f.UI.State != null && f.UI.SelfId == "self", "case-insensitive snapshot rejected"); }),
    ("foreign channel rejected", () => { using var f = new Fixture(); f.Push(Snapshot()); int count = f.UI.ApplyCount; f.Push(Snapshot("other", version: 9, stamp: 20000)); Check(f.UI.ApplyCount == count && Get<JObject>(f.Runtime, "_state")["channel"]!.ToString() == "Room", "foreign state applied"); }),
    ("out-of-order timestamp and version rejected", () => {
        using var f = new Fixture(); f.Push(Snapshot(version: 5, stamp: 10000)); int count = f.UI.ApplyCount;
        f.Push(Snapshot(version: 6, stamp: 9999)); Check(f.UI.ApplyCount == count, "older timestamp applied");
        f.Push(Snapshot(version: 4, stamp: 11000)); Check(f.UI.ApplyCount == count, "older version applied");
        f.Push(Snapshot(version: 6, stamp: 12000)); Check(f.UI.ApplyCount == count + 1, "newer snapshot rejected");
    }),
    ("Reset clears native UI and retains ordering guard", () => {
        using var f = new Fixture(); f.Push(Snapshot(version: 5)); int clears = f.UI.ClearCount;
        Call(f.Runtime, "Reset"); Check(f.UI.State == null && f.UI.SelfId == "" && !f.UI.OperationsEnabled && f.UI.ClearCount == clears + 1, "Reset retained UI membership/permissions");
        Check(Get<object?>(f.Runtime, "_state") == null, "Reset retained runtime state");
        f.Push(Snapshot(version: 4, stamp: 11000)); Check(f.UI.State == null, "Reset lost ordering guard");
    }),
    ("disconnect clears UI and disables operations", () => {
        using var f = new Fixture(); f.Push(Snapshot()); Check(f.UI.OperationsEnabled, "fixture has no enabled room");
        f.Client.IsConnected = false; f.Runtime.Update();
        Check(f.UI.State == null && f.UI.SelfId == "" && !f.UI.OperationsEnabled, "disconnect retained UI state");
        Check(f.UI.Status.Contains("连接"), "disconnect missing connection waiting status");
        f.Runtime.Update(); Check(f.UI.Status.Contains("连接") && !f.UI.OperationsEnabled, "repeated disconnect lost waiting status");
    }),
    ("not-ready channel clears UI", () => {
        using var f = new Fixture(); f.Push(Snapshot()); NetChater.Instance.ChannelReady = false; f.Runtime.Update();
        Check(f.UI.State == null && !f.UI.OperationsEnabled && f.UI.Status.Contains("连接"), "channel-not-ready retained permissions");
    }),
    ("channel change clears UI and waits for snapshot", () => {
        using var f = new Fixture(); f.Push(Snapshot()); f.ChangeChannel();
        Check(f.UI.State == null && f.UI.SelfId == "" && !f.UI.OperationsEnabled && f.UI.Status.Contains("频道"), "channel switch retained prior room or status");
        f.Push(Snapshot("Other", match: "new")); Check(f.UI.State != null && f.UI.Status == "", "new channel snapshot did not restore UI");
    }),
    ("old request success cannot cross channel epoch", () => {
        using var f = new Fixture(); var old = f.Client.Requests.Single();
        f.ChangeChannel(); var current = f.Client.Requests.Last();
        old.Reply(Snapshot("Other", match: "stale", version: 99, stamp: 90000)); f.WaitForQueue(); f.Runtime.Update();
        Check(f.UI.State == null && Get<bool>(f.Runtime, "_busy"), "stale reply changed UI or cleared new request busy flag");
        current.Reply(Snapshot("Other", match: "new")); f.WaitForQueue(); f.Runtime.Update();
        Check((string?)f.UI.State?["matchId"] == "new", "new request failed after stale reply");
    }),
    ("old request failure cannot cross channel epoch", () => {
        using var f = new Fixture(); var old = f.Client.Requests.Single(); f.ChangeChannel();
        old.Completion.SetException(new Chat.Protocol.ChatException { Code = "unknown_command" }); f.WaitForQueue(); f.Runtime.Update();
        Check(!Get<bool>(f.Runtime, "_unsupported") && Get<bool>(f.Runtime, "_busy") && f.UI.Status.Contains("频道"), "stale failure poisoned new channel");
    }),
    ("queued old-channel notification invalidated", () => {
        using var f = new Fixture(); f.Client.Notify(Snapshot("Other", match: "stale")); f.ChangeChannel();
        Check(f.UI.State == null, "old notification handler applied after channel change");
    }),
    ("same-match server clock never rolls back", () => {
        using var f = new Fixture(); f.Push(Snapshot(stamp: 10000)); Time.realtimeSinceStartup = 2;
        f.Push(Snapshot(version: 2, stamp: 11000)); Check(Get<long>(f.Runtime, "_serverNow") == 12000, "same-match clock rolled back from 12000");
        Check(Get<float>(f.Runtime, "_receipt") == 2, "receipt time not rebased");
        f.Push(Snapshot(match: "new", stamp: 11500)); Check(Get<long>(f.Runtime, "_serverNow") == 11500, "new match did not calibrate independently");
    })
};
int failures = 0;
foreach (var test in tests)
{
    try { test.Run(); Console.WriteLine("PASS " + test.Name); }
    catch (Exception ex) { failures++; Console.WriteLine("FAIL " + test.Name + ": " + ex); }
}
Console.WriteLine($"ArcadeRuntime verification: {tests.Length - failures}/{tests.Length} passed");
return failures == 0 ? 0 : 1;

static JObject Snapshot(string channel = "Room", string match = "match", int version = 1, long stamp = 10000) => new()
{
    ["channel"] = channel, ["matchId"] = match, ["version"] = version, ["serverNowMs"] = stamp,
    ["exists"] = true, ["phase"] = "lobby", ["players"] = new JArray(new JObject { ["id"] = "self", ["alive"] = true })
};
static void Check(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
static T Get<T>(object target, string name) => (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;
static void Call(object target, string name) => target.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(target, null);

sealed class Fixture : IDisposable
{
    public ChatClient Client { get; } = new();
    public ArcadeRuntime Runtime { get; } = new();
    public NativeArcadeUI UI => (NativeArcadeUI)typeof(ArcadeRuntime).GetField("_native", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Runtime)!;
    public Fixture()
    {
        Time.unscaledTime = 0; Time.realtimeSinceStartup = 0;
        UnityEngine.SceneManagement.SceneManager.Handle = 1;
        NetChater.Instance.Client = Client; NetChater.Instance.ChannelRevision = 1;
        NetChater.Instance.DesiredChannel = "Room"; NetChater.Instance.ChannelReady = true;
        Runtime.Start(); Runtime.Update();
    }
    public void Push(JObject state) { Client.Notify(state); Runtime.Update(); }
    public void ChangeChannel() { NetChater.Instance.DesiredChannel = "Other"; NetChater.Instance.ChannelRevision++; Runtime.Update(); }
    public void WaitForQueue()
    {
        var queue = (ConcurrentQueue<Action>)typeof(ArcadeRuntime).GetField("_queue", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Runtime)!;
        if (!SpinWait.SpinUntil(() => !queue.IsEmpty, 3000)) throw new TimeoutException("request completion did not reach runtime queue");
    }
    public void Dispose() => Runtime.Dispose();
}
