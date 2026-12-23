using System.Collections.Concurrent;

namespace MelonLoader { public static class MelonLogger { public static void Msg(string text) { } } }
namespace mod.st
{
    public sealed class NetChater
    {
        public static NetChater Instance { get; } = new();
        public SemaphoreSlim ChannelGate { get; } = new(1, 1);
    }
    public sealed class NetPlayer
    {
        public static UnityEngine.GameObject? root;
        public static NetPlayer Instance { get; } = new();
        public Dictionary<string, UnityEngine.GameObject> players = new();
        public ConcurrentDictionary<string, object> FollowplayersList = new();
        public void reset() { players.Clear(); FollowplayersList.Clear(); }
    }
}
namespace Il2CppInutan
{
    public sealed class IHomeSystem
    {
        public static IHomeSystem? sys;
        public int _channelId_k__BackingField;
    }
}
namespace UnityEngine
{
    public sealed class Transform { public void SetParent(Transform parent) { } }
    public sealed class GameObject
    {
        public GameObject(string name) { }
        public Transform transform = new();
    }
}
namespace Chat.Protocol
{
    public sealed class ChatException : Exception
    {
        public string Code { get; }
        public ChatException(string code, string message) : base(message) { Code = code; }
    }
}
namespace Chat.Client
{
    public record ChatMessage(string Channel, string From, string Text, DateTime Timestamp);
    public record ChannelEventInfo(string Type, string Channel, string Nick, DateTime Timestamp, string Reason);
}
namespace Logic.Network.Transport
{
    public sealed record ChannelInfo(string Name, IReadOnlyList<string> Members);
    public enum Outcome { Success, Failure, Hold, IgnoreCancellation }
    public sealed class Attempt
    {
        public Outcome Outcome;
        public bool FailAfterRelease;
        public string Host = "", Nick = "";
        public int Port, WorkerThread;
        public CancellationToken Token;
        public ChatClient Client = null!;
        public TaskCompletionSource<bool> Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Attempt(Outcome outcome) { Outcome = outcome; }
    }
    public sealed class ChatClient : IDisposable
    {
        public static ConcurrentQueue<Attempt> Plans = new();
        public static ConcurrentQueue<Attempt> Attempts = new();
        public static Attempt Plan(Outcome outcome) { var plan = new Attempt(outcome); Plans.Enqueue(plan); return plan; }
        public bool IsConnected { get; private set; }
        public string? Nick { get; private set; }
        public string SessionId => "test-session";
        public string ServerJson => "{}";
        public bool LastListTruncated => false;
        public IReadOnlyList<string> Channels => Array.Empty<string>();
        public bool Disposed { get; private set; }
        public event Action<Chat.Client.ChatMessage>? MessageReceived;
        public event Action<Chat.Client.ChannelEventInfo>? ChannelEvent;
        public event Action<string, string>? RawNotification;
        public event Action<string>? Disconnected;
        public async Task ConnectAsync(string host, int port, string nick, CancellationToken token, int nicknameRetryCount)
        {
            if (!Plans.TryDequeue(out var plan)) throw new InvalidOperationException("Unplanned transport attempt");
            plan.Host = host; plan.Port = port; plan.Nick = nick; plan.Token = token;
            plan.Client = this; plan.WorkerThread = Environment.CurrentManagedThreadId;
            Attempts.Enqueue(plan); plan.Started.TrySetResult(true);
            if (plan.Outcome == Outcome.Hold) await plan.Release.Task.WaitAsync(token).ConfigureAwait(false);
            if (plan.Outcome == Outcome.IgnoreCancellation) await plan.Release.Task.ConfigureAwait(false);
            if (plan.Outcome == Outcome.Failure || plan.FailAfterRelease)
            {
                EmitDisconnect("handshake failed");
                throw new Chat.Protocol.ChatException("test_failure", "scripted handshake failure");
            }
            if (plan.Outcome != Outcome.IgnoreCancellation) token.ThrowIfCancellationRequested();
            Nick = nick; IsConnected = true;
        }
        public void EmitDisconnect(string reason = "transport lost") { IsConnected = false; Disconnected?.Invoke(reason); }
        public void EmitRaw(string command) => RawNotification?.Invoke(command, "{}");
        public void Dispose() { Disposed = true; IsConnected = false; }
        public Task LeaveAsync(string channel, CancellationToken token) => Task.CompletedTask;
        public Task<IReadOnlyList<string>> JoinAsync(string channel, CancellationToken token) => Task.FromResult<IReadOnlyList<string>>(Array.Empty<string>());
        public Task<IReadOnlyList<ChannelInfo>> ListAsync(CancellationToken token) => Task.FromResult<IReadOnlyList<ChannelInfo>>(Array.Empty<ChannelInfo>());
        public Task SendAsync(string channel, string text, CancellationToken token) => Task.CompletedTask;
        public Task<string> RequestRawAsync(string command, string json, CancellationToken token) => Task.FromResult("{}");
    }
}
