using Chat.Client;
using MelonLoader;
using mod.Network;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace mod.st
{
    /// <summary>Host-owned compatibility facade. All business transport lives in the attached Logic backend.</summary>
    public sealed partial class NetChater : IDisposable
    {
        public static NetChater Instance { get; private set; } = new();
        public const string PublicHost = "113.219.237.106";
        public const int PublicPort = 15602;
        private readonly object _state = new();
        private volatile Binding? _binding;
        private ChatClient? _client;
        private long _providerGeneration, _closedEpoch = long.MinValue;
        private bool _disposed, _wantConnected;
        public SemaphoreSlim ChannelGate { get; } = new(1, 1);
        public string Host = PublicHost;
        public int Port = PublicPort;
        public string BaseNick = "ModPlayer";
        public ChatClient? Client
        {
            get
            {
                ChatClient? retired, current;
                lock (_state) { retired = EnsureProxy(); current = _client; }
                retired?.Invalidate("业务连接已更换");
                return current;
            }
        }
        public IBusinessConnection? Connection => Client;
        public string DesiredChannel => _binding?.Backend.DesiredChannel ?? "";
        public int ChannelRevision => _binding?.Backend.ChannelRevision ?? 0;
        public bool ChannelReady => _binding?.Backend.ChannelReady == true;
        public bool IsConnected => _binding?.Backend.IsConnected == true;
        public bool IsConnecting => _binding?.Backend.IsConnecting == true;
        public string? Nick => _binding?.Backend.Nick;
        public IReadOnlyList<string> Channels => _binding?.Backend.Channels ?? Array.Empty<string>();
        public event Action<ChatMessage>? OnMessageReceived;
        public event Action<ChannelEventInfo>? OnChannelEvent;
        public event Action<bool, string>? OnConnectionChanged;
        public event Action? OnChannelReady;
        public static string HideEndpoint(string text) => (text ?? "").Replace(PublicHost + ":" + PublicPort, "公网服务器").Replace(PublicHost, "公网服务器");
        private static void Log(string text) => MelonLogger.Msg("[Chat] " + HideEndpoint(text));

        private sealed class Binding
        {
            public readonly IBusinessNetworkBackend Backend;
            public readonly long Generation;
            public readonly Action<ChatMessage> Message;
            public readonly Action<ChannelEventInfo> Channel;
            public readonly Action<bool, string> Changed;
            public readonly Action Ready;
            public readonly Action<long, string, string> Notification;
            public readonly Action<long, string> Closed;
            public Binding(NetChater owner, IBusinessNetworkBackend backend, long generation)
            {
                Backend = backend; Generation = generation;
                Message = value => { if (owner.IsBinding(this)) owner.OnMessageReceived?.Invoke(value); };
                Channel = value => { if (owner.IsBinding(this)) owner.OnChannelEvent?.Invoke(value); };
                Changed = (connected, reason) => { if (owner.IsBinding(this)) { _ = owner.Client; owner.OnConnectionChanged?.Invoke(connected, reason); } };
                Ready = () => { if (owner.IsBinding(this)) owner.OnChannelReady?.Invoke(); };
                Notification = (epoch, command, json) => owner.Notify(this, epoch, command, json);
                Closed = (epoch, reason) => owner.CloseProxy(this, epoch, reason);
            }
            public void Subscribe()
            {
                Backend.MessageReceived += Message; Backend.ChannelEvent += Channel;
                Backend.ConnectionChanged += Changed; Backend.ChannelBecameReady += Ready;
                Backend.Notification += Notification; Backend.ConnectionClosed += Closed;
            }
            public void Unsubscribe()
            {
                Backend.MessageReceived -= Message; Backend.ChannelEvent -= Channel;
                Backend.ConnectionChanged -= Changed; Backend.ChannelBecameReady -= Ready;
                Backend.Notification -= Notification; Backend.ConnectionClosed -= Closed;
            }
        }
        private bool IsBinding(Binding binding) => !_disposed && ReferenceEquals(_binding, binding);
        public void AttachBackend(IBusinessNetworkBackend backend)
        {
            if (backend == null) throw new ArgumentNullException(nameof(backend));
            bool restore;
            lock (_state)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(NetChater));
                if (ReferenceEquals(_binding?.Backend, backend)) return;
                if (_binding != null) throw new InvalidOperationException("A business backend is already attached");
                _closedEpoch = long.MinValue;
                _binding = new Binding(this, backend, ++_providerGeneration);
                _binding.Subscribe(); EnsureProxy(); restore = _wantConnected;
            }
            if (restore) Connect();
        }
        public void DetachBackend(IBusinessNetworkBackend backend)
        {
            Binding? old; ChatClient? proxy;
            lock (_state)
            {
                old = _binding;
                if (old == null || !ReferenceEquals(old.Backend, backend)) return;
                _binding = null; ++_providerGeneration;
                proxy = _client; _client = null;
            }
            old.Unsubscribe();
            proxy?.Invalidate("业务模块已卸载");
            // The module owns backend disposal. Keep the user's connection intent for its replacement.
        }
        public void AttachRuntime(IBusinessNetworkBackend backend) => AttachBackend(backend);
        public void DetachRuntime(IBusinessNetworkBackend backend) => DetachBackend(backend);
        // Caller holds _state; retire outside that lock because Disconnected invokes consumers.
        private ChatClient? EnsureProxy()
        {
            var current = _binding;
            if (current == null) return null;
            long epoch = current.Backend.ConnectionEpoch;
            if (epoch == _closedEpoch || !current.Backend.IsConnected)
            {
                ChatClient? disconnected = _client; _client = null;
                return disconnected;
            }
            ChatClient? retired = null;
            if (_client == null || !_client.Matches(current.Generation, epoch))
            {
                retired = _client;
                _client = new ChatClient(this, current.Generation, epoch);
            }
            _client.UpdateMetadata(current.Backend.Nick, current.Backend.Channels,
                current.Backend.SessionId, current.Backend.ServerJson, current.Backend.LastListTruncated);
            return retired;
        }
        private void Notify(Binding binding, long epoch, string command, string json)
        {
            ChatClient? proxy, retired;
            lock (_state)
            {
                if (!IsBinding(binding) || epoch != binding.Backend.ConnectionEpoch || epoch == _closedEpoch) return;
                retired = EnsureProxy(); proxy = _client;
            }
            retired?.Invalidate("业务连接已更换");
            proxy?.Notify(command, json);
        }
        private void CloseProxy(Binding binding, long epoch, string reason)
        {
            ChatClient? proxy = null;
            lock (_state)
            {
                if (!IsBinding(binding)) return;
                if (epoch == binding.Backend.ConnectionEpoch) _closedEpoch = epoch;
                if (_client?.Matches(binding.Generation, epoch) == true) { proxy = _client; _client = null; }
            }
            proxy?.Invalidate(reason);
        }
        internal bool IsProxyCurrent(long generation, long epoch)
        {
            var binding = _binding;
            return !_disposed && binding != null && binding.Generation == generation &&
                binding.Backend.ConnectionEpoch == epoch && epoch != _closedEpoch && binding.Backend.IsConnected;
        }
        internal async Task<string> RequestAsync(long generation, long epoch, string command, string json, CancellationToken token)
        {
            IBusinessNetworkBackend backend;
            lock (_state)
            {
                token.ThrowIfCancellationRequested();
                if (!IsProxyCurrent(generation, epoch)) throw new BusinessNetworkException("stale_connection", "业务连接已失效");
                backend = _binding!.Backend;
            }
            string reply = await backend.RequestAsync(epoch, command, json, token).ConfigureAwait(false);
            if (!IsProxyCurrent(generation, epoch)) throw new BusinessNetworkException("stale_connection", "业务连接已更换，忽略旧响应");
            return reply;
        }
        public void Connect(string? host = null, int? port = null, string? nick = null) => _ = ConnectObserved(host ?? Host, port ?? Port, nick ?? BaseNick);
        private async Task ConnectObserved(string host, int port, string nick)
        {
            try { await ConnectAsync(host, port, nick).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log("连接失败：" + e.Message); }
        }
        public Task ConnectAsync(string host, int port, string nick, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535) throw new ArgumentException("服务器地址或端口无效");
            if (string.IsNullOrWhiteSpace(nick)) throw new ArgumentException("请进入游戏取得当前角色名后连接");
            IBusinessNetworkBackend? backend;
            string targetHost = host.Trim().Trim('[', ']');
            lock (_state)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(NetChater));
                cancellationToken.ThrowIfCancellationRequested();
                Host = targetHost; Port = port; BaseNick = nick; _wantConnected = true;
                backend = _binding?.Backend;
            }
            return backend?.ConnectAsync(targetHost, port, nick, cancellationToken) ?? Task.CompletedTask;
        }
        public void Disconnect()
        {
            IBusinessNetworkBackend? backend;
            lock (_state) { _wantConnected = false; backend = _binding?.Backend; }
            backend?.Disconnect();
            _ = Client;
        }
        public void Tick()
        {
            if (_disposed) return;
            _binding?.Backend.Tick();
            _ = Client;
        }
        public void RefreshRoster() => _binding?.Backend.RefreshRoster();
        public void Send(string text)
        {
            var binding = _binding;
            if (binding == null) { Log("业务模块尚未就绪，无法发送"); return; }
            binding.Backend.Send(text);
        }
        public void Join(string channel) => Log("频道自动跟随游戏，无需手动加入");
        public void Leave(string channel) => Log("频道自动跟随游戏；使用 net disconnect 断开");
        public void Dispose()
        {
            IBusinessNetworkBackend? backend;
            lock (_state) { if (_disposed) return; _wantConnected = false; backend = _binding?.Backend; }
            if (backend != null) { DetachBackend(backend); backend.Dispose(); }
            lock (_state) _disposed = true;
        }
    }
}
