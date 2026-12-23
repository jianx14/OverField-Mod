using Newtonsoft.Json.Linq;

namespace Chat.Client
{
    internal sealed class ChatClient
    {
        public bool IsConnected { get; set; } = true;
        public string SessionId { get; set; } = "self";
        public event Action<string, string>? JsonNotification;
        public void NotifyEnvelope(JObject envelope) => JsonNotification?.Invoke("ARCADE_EVENT", envelope.ToString());
        public List<Request> Requests { get; } = new();
        public Task<string> RequestJsonAsync(string command, string json, CancellationToken token = default)
        {
            var request = new Request(command, JObject.Parse(json));
            Requests.Add(request);
            return request.Completion.Task;
        }
        public void Notify(JObject state) => JsonNotification?.Invoke("ARCADE_EVENT", new JObject { ["arcade"] = state }.ToString());
    }
    internal sealed record Request(string Command, JObject Fields)
    {
        public TaskCompletionSource<string> Completion { get; } = new();
        public void Reply(JObject state) => Completion.SetResult(new JObject { ["arcade"] = state }.ToString());
    }
}
namespace Chat.Protocol
{
    internal sealed class ChatException : Exception { public string Code { get; init; } = ""; }
}
namespace mod
{
    internal sealed class NetChater
    {
        public static NetChater Instance { get; } = new();
        public Chat.Client.ChatClient? Client { get; set; }
        public int ChannelRevision { get; set; }
        public string DesiredChannel { get; set; } = "";
        public bool ChannelReady { get; set; }
    }
}
namespace mod.st
{
    internal sealed class TipMsgCore
    {
        public static TipMsgCore? i = null;
        public string mainplayername = "self";
        public object? mainplayer = null;
        public static Action<string, string>? Tip_actions;
    }
}
namespace MelonLoader
{
    internal static class MelonLogger { public static void Msg(string message) { } }
    internal static class MelonEvents { public static Event OnGUI { get; } = new(); }
    internal sealed class Event { public void Subscribe(Action callback) { } public void Unsubscribe(Action callback) { } }
}
namespace MelonLoader.Utils
{
    internal static class MelonEnvironment { public static string UserDataDirectory => throw new InvalidOperationException("Tests must inject a temporary wallet path"); }
}
namespace UnityEngine
{
    internal static class Time { public static float unscaledTime; public static float realtimeSinceStartup; }
    internal readonly record struct Rect(float X, float Y, float Width, float Height);
    internal static class GUI { public static Skin skin { get; } = new(); }
    internal sealed class Skin { public object box { get; } = new(); }
    internal static class GUILayout
    {
        public static void BeginArea(Rect rect, object style) { }
        public static void EndArea() { }
        public static void Label(string value) { }
        public static bool Button(string value) => false;
    }
}
namespace UnityEngine.SceneManagement
{
    internal readonly record struct Scene(int handle);
    internal static class SceneManager { public static int Handle = 1; public static Scene GetActiveScene() => new(Handle); }
}
namespace ArcadeModule
{
    // Observes the runtime/UI contract only; actual Unity rendering is not exercised.
    internal sealed class NativeArcadeUI : IDisposable
    {
        public JObject? State { get; private set; }
        public string SelfId { get; private set; } = "";
        public string Status { get; private set; } = "";
        public int ApplyCount { get; private set; }
        public int ClearCount { get; private set; }
        public int OpenCount { get; private set; }
        public bool OperationsEnabled => State != null && Status.Length == 0;
        public Action? LeaveRequested { get; set; }
        public Action<string>? RoomSelected { get; set; }
        public string SelectedGameType { get; set; } = "blocks";
        public Action<string>? GameSelected { get; set; }
        public Action<string>? JoinRequestedMatch { get; set; }
        public JArray Rooms { get; private set; } = new();
        public void ApplyRooms(JArray rooms, string selected, string self) { Rooms = (JArray)rooms.DeepClone(); }
        public NativeArcadeUI(Action open, Action create, Action join, Action start) { }
        public static void SuppressCarryHall(bool force = false) { }
        public void Install() { }
        public void Hide() { }
        public bool ThrowOnDispose { get; set; }
        public void Dispose() { if(ThrowOnDispose) throw new InvalidOperationException("native cleanup failed"); }
        public static int LocalHeadId { get; set; } = 123;
        public bool MembersOnly { get; private set; }
        public void OpenCustomRoom(bool membersOnly = false) { OpenCount++; MembersOnly = membersOnly; }
        public void SetStatus(string status) => Status = status;
        public void ClearState(string status = "") { State = null; SelfId = ""; ClearCount++; SetStatus(status); }
        public void Apply(JObject state, string selfId) { State = state; SelfId = selfId; ApplyCount++; }
    }
    internal sealed class NativeArcadeBeacon : IDisposable
    {
        public NativeArcadeBeacon(Action<JObject> send, Action<string> join, Action hide, Action<string> notice, Action leave, Action<string> view, Action<string> start) { }
        public void Tick() { }
        public void Clear() { }
        public void DisablePublishing() { }
        public void Acknowledge(JObject? beacon) { }
        public void Apply(JObject state, string selfId) { }
        public void ApplyRooms(JArray rooms, string self) { }
        public void Dispose() { }
    }
    internal sealed class ArcadeWorld : IDisposable
    {
        public bool SceneChanged => false;
        public bool HasFallen => false;
        public void Begin(int seed, int index) { }
        public void Tick(long elapsed) { }
        public void Award(int rank, int dance, JArray? ranking, string self) { }
        public void Restore() { }
        public void Dispose() { }
    }
    internal sealed class DoudizhuTable : IDisposable
    {
        public bool Visible { get; private set; }
        public bool Expanded => Visible;
        public void Apply(JObject? state,string self) { Visible=(string?)state?["gameType"]=="doudizhu" && (string?)state["phase"]!="lobby"; }
        public void Clear() { Visible=false; }
        public void Open() { }
        public void SetNotice(string text) { }
        public void SetWallet(JObject wallet) { Wallet = (JObject)wallet.DeepClone(); }
        public JObject? Wallet { get; private set; }
        public void Draw(bool busy,Action<string,JObject?> send,Action leave) { }
        public JObject Diagnostics(bool busy) => new JObject();
        public void Dispose() { }
    }
    internal sealed class DoudizhuInputBlock : IDisposable
    {
        public bool Blocked { get; private set; }
        public void Sync(bool expanded) => Blocked=expanded;
        public object Diagnostics() => new { blocked=Blocked };
        public void Dispose() => Blocked=false;
    }
    internal sealed class NativeScratchEntry : IDisposable
    {
        private readonly Action _open;
        public NativeScratchEntry(Action open) => _open = open;
        public void Install() { }
        public void Tick() { }
        public JObject Verify(string action) { if (action == "press") _open(); return new JObject(); }
        public void Dispose() { }
    }
    internal sealed class ScratchCardPanel
    {
        private readonly DoudizhuWallet _wallet;
        public ScratchCardPanel(DoudizhuWallet wallet, Action walletChanged) => _wallet = wallet;
        public bool Visible { get; private set; }
        public void Open() { _wallet.RefreshScratch(); Visible = true; }
        public void Close() => Visible = false;
        public void Draw() { }
    }
}
