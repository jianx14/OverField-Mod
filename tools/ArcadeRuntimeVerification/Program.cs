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
    ("DDZ member state opens table without platform or podium", () => {
        using var f=new Fixture(); var s=Snapshot(); s["gameType"]="doudizhu"; s["phase"]="playing";
        f.Push(s); Check(Get<DoudizhuTable>(f.Runtime,"_table").Visible && Get<string>(f.Runtime,"_playing")=="", "DDZ invoked blocks game or failed table");
        s["phase"]="finished"; s["version"]=2; f.Push(s);
        Check(Get<DoudizhuTable>(f.Runtime,"_table").Visible && Get<string>(f.Runtime,"_podium")=="", "DDZ invoked podium");
        f.Client.IsConnected=false; f.Runtime.Update(); Check(!Get<DoudizhuTable>(f.Runtime,"_table").Visible,"DDZ table remained after disconnect");
    }),
    ("foreign DDZ event cannot open a private table", () => {
        using var f=new Fixture(); var s=Snapshot(); s["gameType"]="doudizhu"; s["phase"]="playing"; s["players"]=new JArray(new JObject { ["id"]="other" }); f.Push(s);
        Check(!Get<DoudizhuTable>(f.Runtime,"_table").Visible,"foreign hand table opened");
    }),
    ("DDZ exit during snapshot queues leave and clears private table", () => {
        using var f=new Fixture(); var s=Snapshot(); s["gameType"]="doudizhu"; s["phase"]="cancelled";
        f.Push(s); Check(Get<bool>(f.Runtime,"_busy"),"fixture must hold initial snapshot in flight");
        f.UI.LeaveRequested!();
        Check(f.Client.Requests.Count==1 && Get<string>(f.Runtime,"_pendingLeave")=="match","busy exit was dropped or sent concurrently");
        f.Client.Requests[0].Reply(s); f.WaitForQueue(); f.Runtime.Update();
        var leave=f.Client.Requests.Last();
        Check((string?)leave.Fields["action"]=="leave" && (string?)leave.Fields["matchId"]=="match","queued leave did not retain room identity");
        leave.Reply(new JObject { ["exists"]=false,["phase"]="idle",["channel"]="Room",["serverNowMs"]=11000 });
        f.WaitForQueue(); f.Runtime.Update();
        Check(!Get<DoudizhuTable>(f.Runtime,"_table").Visible && Get<string>(f.Runtime,"_pendingLeave")=="" && (bool?)f.UI.State?["exists"]!=true,"exit retained private table or membership");
    }),
    ("DDZ play action retains exact match and cards payload", () => {
        using var f=new Fixture(); f.Client.Requests[0].Reply(Snapshot()); f.WaitForQueue(); f.Runtime.Update();
        typeof(ArcadeRuntime).GetMethod("Send",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(f.Runtime,new object?[] { "play",new JObject { ["cards"]=new JArray(0,1,2) },null });
        var r=f.Client.Requests.Last().Fields;
        Check((string?)r["matchId"]=="match" && r["cards"] is JArray c && c.Count==3 && r["beacon"]==null,"play payload routed as beacon or lost room");
    }),
    ("passive snapshot never disables the DDZ table", () => {
        using var f=new Fixture(); f.Push(Snapshot());
        Check(Get<bool>(f.Runtime,"_busy"),"snapshot was not in flight");
        Check(!(bool)typeof(ArcadeRuntime).GetProperty("TableBusy",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.Runtime)!,"passive poll dims table");
    }),
    ("DDZ click during snapshot is sent once with immutable cards", () => {
        using var f=new Fixture(); var state=Snapshot(); f.Push(state);
        var cards=new JObject { ["cards"]=new JArray(0,1,2) };
        Send(f.Runtime,"play",cards); cards["cards"]=new JArray(9);
        Send(f.Runtime,"pass");
        Check(f.Client.Requests.Count==1,"request bypassed single flight");
        f.Client.Requests[0].Reply(state); f.WaitForQueue(); f.Runtime.Update();
        var r=f.Client.Requests.Last().Fields;
        Check(f.Client.Requests.Count==2 && (string?)r["action"]=="play" && (string?)r["matchId"]=="match" && r["cards"]!.Values<int>().SequenceEqual(new[]{0,1,2}),"queued click lost, duplicated or payload changed");
        Check((bool)typeof(ArcadeRuntime).GetProperty("TableBusy",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(f.Runtime)!,"mutating request did not lock actions");
    }),
    ("DDZ queued action cannot cross room identity", () => {
        using var f=new Fixture(); f.Push(Snapshot()); Send(f.Runtime,"pass");
        f.Push(Snapshot(match:"new",stamp:11000));
        f.Client.Requests[0].Reply(Snapshot(match:"new",stamp:12000)); f.WaitForQueue(); f.Runtime.Update();
        Check(!f.Client.Requests.Any(r=>(string?)r.Fields["action"]=="pass"),"queued action reached a different room");
    }),
    ("DDZ queued click is cleared on scene reset", () => {
        using var f=new Fixture(); f.Push(Snapshot()); Send(f.Runtime,"pass");
        UnityEngine.SceneManagement.SceneManager.Handle=2; f.Runtime.Update();
        f.Client.Requests[0].Reply(Snapshot()); f.WaitForQueue(); f.Runtime.Update();
        Check(!f.Client.Requests.Any(r=>(string?)r.Fields["action"]=="pass"),"scene reset replayed a click");
    }),
    ("DDZ leave wins over a queued play", () => {
        using var f=new Fixture(); f.Push(Snapshot()); Send(f.Runtime,"play",new JObject { ["cards"]=new JArray(0) });
        f.UI.LeaveRequested!(); f.Client.Requests[0].Reply(Snapshot()); f.WaitForQueue(); f.Runtime.Update();
        Check((string?)f.Client.Requests.Last().Fields["action"]=="leave" && !f.Client.Requests.Any(r=>(string?)r.Fields["action"]=="play"),"leave replayed queued play");
    }),
    ("DDZ create action transmits selected card type", () => {
        using var f=new Fixture(); f.Client.Requests[0].Reply(new JObject { ["exists"]=false,["phase"]="idle",["channel"]="Room",["serverNowMs"]=10000 }); f.WaitForQueue(); f.Runtime.Update(); f.UI.SelectedGameType="doudizhu";
        typeof(ArcadeRuntime).GetMethod("Send",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(f.Runtime,new object?[] { "create",null,null });
        Check((string?)f.Client.Requests.Last().Fields["gameType"]=="doudizhu","create omitted DDZ game type");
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
    ("native cleanup failure still releases DDZ input and current owner", () => {
        using var f=new Fixture(); var s=Snapshot(); s["gameType"]="doudizhu"; s["phase"]="playing"; f.Push(s);
        var input=Get<DoudizhuInputBlock>(f.Runtime,"_tableInput");
        Check(input.Blocked,"table did not acquire input");
        f.UI.ThrowOnDispose=true;
        try { f.Runtime.Dispose(); throw new Exception("missing native cleanup failure"); }
        catch(InvalidOperationException) { }
        Check(!input.Blocked && ArcadeRuntime.Current==null,"native cleanup exception stranded input lock");
    }),
    ("wallet report travels with requests and accepted capped finish settles once", () => {
        using var f = new Fixture();
        Check((long?)f.Client.Requests[0].Fields["beanBalance"]==10000,"initial local beans were not reported");
        var s=Snapshot(version:3); s["gameType"]="doudizhu"; s["phase"]="finished";
        s["players"]=new JArray(new JObject { ["id"]="self" },new JObject { ["id"]="b" },new JObject { ["id"]="c" });
        s["ddz"]=new JObject { ["landlordId"]="self",["winnerSide"]="landlord",["reason"]="empty_hand",["bids"]=new JArray(new JObject { ["id"]="self",["value"]=3 }),["bombCount"]=2,["multiplier"]=4,["settlementCap"]=1000 };
        f.Push(s);
        var wallet=Get<DoudizhuWallet>(f.Runtime,"_wallet");
        Check((long?)wallet.Diagnostics()["balance"]==11000,"server cap not applied to landlord win");
        Check((long?)Get<DoudizhuTable>(f.Runtime,"_table").Wallet?["balance"]==11000,"settled beans did not reach table");
        f.Push((JObject)s.DeepClone());
        var stale=(JObject)s.DeepClone(); stale["version"]=2; stale["ddz"]!["winnerSide"]="farmers"; f.Push(stale);
        Check((long?)wallet.Diagnostics()["balance"]==11000,"repeat/stale snapshot changed balance");
        f.ChangeChannel(); Check((long?)wallet.Diagnostics()["balance"]==11000,"channel reset cleared beans");
    }),
    ("wallet ignores foreign and cancelled results", () => {
        using var f=new Fixture(); var s=Snapshot(); s["gameType"]="doudizhu"; s["phase"]="cancelled";
        s["players"]=new JArray(new JObject { ["id"]="self" },new JObject { ["id"]="b" },new JObject { ["id"]="c" });
        s["ddz"]=new JObject { ["landlordId"]="self",["winnerSide"]="landlord",["reason"]="empty_hand",["bids"]=new JArray(new JObject { ["id"]="self",["value"]=3 }),["bombCount"]=0,["multiplier"]=1,["settlementCap"]=10000 };
        f.Push(s); var foreign=(JObject)s.DeepClone(); foreign["matchId"]="foreign"; foreign["phase"]="finished"; foreign["players"]![0]!["id"]="other"; f.Push(foreign);
        Check((long?)Get<DoudizhuWallet>(f.Runtime,"_wallet").Diagnostics()["balance"]==10000,"cancelled or foreign game settled");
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
static void Send(ArcadeRuntime target,string action,JObject? data=null) => typeof(ArcadeRuntime).GetMethod("Send",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,new object?[]{action,data,null});

sealed class Fixture : IDisposable
{
    public ChatClient Client { get; } = new();
    private readonly string walletDir = Path.Combine(AppContext.BaseDirectory, "wallet-fixtures", Guid.NewGuid().ToString("N"));
    public ArcadeRuntime Runtime { get; }
    public NativeArcadeUI UI => (NativeArcadeUI)typeof(ArcadeRuntime).GetField("_native", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(Runtime)!;
    public Fixture()
    {
        Runtime = new ArcadeRuntime(Path.Combine(walletDir, "wallet.json"));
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
    public void Dispose() { try { Runtime.Dispose(); } finally { if(Directory.Exists(walletDir)) Directory.Delete(walletDir, true); } }
}
