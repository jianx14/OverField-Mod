#nullable enable
using Logic.Network.Transport;
using mod.Network;
using mod.st;
using Chat.Protocol;
using Il2CppInutan;
using MelonLoader;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace Logic.Network
{
    /// <summary>Collectible business transport. The host owns connection intent and the shared channel gate.</summary>
    public sealed class BusinessNetworkRuntime : IBusinessNetworkBackend
    {
        public const string PublicHost = "113.219.237.106";
        public const int PublicPort = 15602;
        private readonly object _state = new();
        private readonly ConcurrentQueue<Action> _main = new();
        private ChatClient? _client;
        private CancellationTokenSource? _connection;
        private Task _connectTask = Task.CompletedTask;
        private long _generation;
        private int _channelRevision;
        private string _activeHost = "";
        private int _activePort;
        private string _activeNick = "";
        private const int ReconnectLimit = 5;
        private static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(2);
        private int _reconnectRemaining;
        private DateTime _reconnectAt;
        private string _desiredChannel = "", _joinedChannel = "";
        private bool _channelBusy, _disposed;
        private DateTime _retryAt;
        public long ConnectionEpoch => Interlocked.Read(ref _generation);
        public string SessionId => _client?.SessionId ?? string.Empty;
        public string ServerJson => _client?.ServerJson ?? string.Empty;
        public bool LastListTruncated => _client?.LastListTruncated ?? false;
        private readonly SemaphoreSlim ChannelGate;
        public BusinessNetworkRuntime() : this(NetChater.Instance) { }
        public BusinessNetworkRuntime(NetChater host) { ChannelGate = (host ?? throw new ArgumentNullException(nameof(host))).ChannelGate; }
        public string DesiredChannel => _desiredChannel;
        public int ChannelRevision => Volatile.Read(ref _channelRevision);
        public bool ChannelReady => IsConnected && !_channelBusy && _desiredChannel.Length > 0 &&
            _joinedChannel == _desiredChannel && Channels.Count == 1 && Channels[0] == _desiredChannel;
        public bool IsConnected => _client?.IsConnected == true;
        public bool IsConnecting { get; private set; }
        public string? Nick => _client?.Nick;
        public IReadOnlyList<string> Channels => _client?.Channels ?? Array.Empty<string>();
        public event Action<Chat.Client.ChatMessage>? MessageReceived;
        public event Action<Chat.Client.ChannelEventInfo>? ChannelEvent;
        public event Action<bool, string>? ConnectionChanged;
        public event Action? ChannelBecameReady;
        private bool Current(long generation, ChatClient client) => !_disposed && generation == Volatile.Read(ref _generation) && ReferenceEquals(_client, client);
        private void Queue(long generation, Action action)
        {
            lock (_state)
                if (!_disposed && generation == _generation)
                    _main.Enqueue(() => { if (!_disposed && generation == _generation) action(); });
        }
        public static string HideEndpoint(string text) => (text ?? "").Replace(PublicHost + ":" + PublicPort, "公网服务器").Replace(PublicHost, "公网服务器");
        private static void Log(string text) => MelonLogger.Msg("[Chat] " + HideEndpoint(text));

        public Task ConnectAsync(string host, int port, string nick, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(host) || port < 1 || port > 65535) throw new ArgumentException("服务器地址或端口无效");
            if (string.IsNullOrWhiteSpace(nick)) throw new ArgumentException("请进入游戏取得当前角色名后连接");
            host = host.Trim().Trim('[', ']');
            lock (_state)
            {
                if (_disposed) throw new ObjectDisposedException(nameof(BusinessNetworkRuntime));
                cancellationToken.ThrowIfCancellationRequested();
                // 手动操作接管后停止自动重试，即使复用同地址的在途连接。
                _reconnectRemaining = 0;
                if (string.Equals(_activeHost, host, StringComparison.OrdinalIgnoreCase) && _activePort == port)
                {
                    if (IsConnected) return Task.CompletedTask;
                    if (IsConnecting && !_connectTask.IsCompleted) return _connectTask.WaitAsync(cancellationToken);
                }
                _activeHost = host; _activePort = port; _activeNick = nick;
                // 启动和手动连接均只尝试一次；只有已建立的连接意外断开才启动重连。
                StartConnection(automatic: false);
                return _connectTask.WaitAsync(cancellationToken);
            }
        }
        // 调用方持有 _state；每次尝试都使用新连接代次，丢弃旧连接的通知。
        private void StartConnection(bool automatic)
        {
            InvalidateConnection();
            long generation = _generation;
            var lifetime = new CancellationTokenSource();
            _connection = lifetime;
            IsConnecting = true;
            string host = _activeHost, nick = _activeNick;
            int port = _activePort;
            CancellationToken token = lifetime.Token;
            _connectTask = Task.Run(() => ConnectCore(host, port, nick, generation, token, automatic));
            _ = _connectTask.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        }
        private void InvalidateConnection()
        {
            Interlocked.Increment(ref _generation);
            Interlocked.Increment(ref _channelRevision);
            _joinedChannel = ""; _channelBusy = false; _retryAt = default;
            _connection?.Cancel();
            _connection?.Dispose(); _connection = null;
            var old = _client; _client = null; old?.Dispose();
            IsConnecting = false;
        }
        private async Task ConnectCore(string host, int port, string nick, long generation, CancellationToken token, bool automatic)
        {
            ChatClient? client = null;
            bool locked = false;
            try
            {
                await ChannelGate.WaitAsync(token).ConfigureAwait(false); locked = true;
                lock (_state)
                {
                    token.ThrowIfCancellationRequested();
                    if (_disposed || generation != _generation) throw new OperationCanceledException(token);
                    client = new ChatClient(); _client = client;
                }
                ChatClient connection = client;
                connection.MessageReceived += msg =>
                {
                    int revision = ChannelRevision;
                    Queue(generation, () => { if (Current(generation, connection) && revision == ChannelRevision && ChannelReady && msg.Channel == DesiredChannel) MessageReceived?.Invoke(new Chat.Client.ChatMessage(msg.Channel, msg.From, msg.Text, msg.Timestamp)); });
                };
                connection.ChannelEvent += evt =>
                {
                    int revision = ChannelRevision;
                    Queue(generation, () =>
                    {
                        if (!Current(generation, connection) || revision != ChannelRevision || !ChannelReady || evt.Channel != DesiredChannel) return;
                        // Legacy NetPlayer handlers use Add/indexers: suppress duplicate and already-removed roster events.
                        if (NetPlayer.root != null && ((evt.Type == "join" && NetPlayer.Instance.players.ContainsKey(evt.Nick)) ||
                            (evt.Type == "leave" && !NetPlayer.Instance.players.ContainsKey(evt.Nick)))) return;
                        ChannelEvent?.Invoke(new Chat.Client.ChannelEventInfo(evt.Type, evt.Channel, evt.Nick, evt.Timestamp, evt.Reason));
                    });
                };
                connection.RawNotification += (command, payload) => Queue(generation, () =>
                {
                    if (Current(generation, connection)) Notification?.Invoke(generation, command, payload);
                });
                connection.Disconnected += reason => Queue(generation, () =>
                {
                    // 未完成握手的启动失败由 ConnectCore 处理，不进入断线重连。
                    if (!Current(generation, connection) || string.IsNullOrEmpty(connection.Nick)) return;
                    try { ConnectionClosed?.Invoke(generation, HideEndpoint(reason)); }
                    finally
                    {
                        lock (_state)
                        {
                            if (Current(generation, connection))
                            {
                                InvalidateConnection();
                                _reconnectRemaining = ReconnectLimit;
                                _reconnectAt = DateTime.UtcNow + ReconnectDelay;
                            }
                        }
                    }
                    ResetRoster();
                    ConnectionChanged?.Invoke(false, HideEndpoint(reason));
                    Log("连接已断开：" + reason);
                });
                await connection.ConnectAsync(host, port, nick, token, nicknameRetryCount: 10).ConfigureAwait(false);
                lock (_state)
                {
                    if (Current(generation, connection)) _reconnectRemaining = 0;
                }
                Queue(generation, () => Log("已连接，昵称：" + connection.Nick + "；等待游戏频道同步"));
            }
            catch (Exception e)
            {
                lock (_state)
                {
                    if (generation == _generation) { _client = null; client?.Dispose(); }
                }
                Queue(generation, () =>
                {
                    ResetRoster();
                    ConnectionChanged?.Invoke(false, HideEndpoint(e.Message));
                    if (automatic) Log(_reconnectRemaining == 0
                        ? "重连失败，已尝试 5 次，停止自动连接"
                        : "重连失败：" + e.Message);
                });
                if (e is ChatException protocolError) throw new BusinessNetworkException(protocolError.Code, protocolError.Message);
                throw;
            }
            finally
            {
                if (locked) ChannelGate.Release();
                lock (_state)
                {
                    if (generation == _generation)
                    {
                        IsConnecting = false;
                        _reconnectAt = DateTime.UtcNow + ReconnectDelay;
                    }
                }
            }
        }
        public void Disconnect()
        {
            long generation;
            lock (_state) { _reconnectRemaining = 0; InvalidateConnection(); generation = _generation; }
            Queue(generation, () => { ResetRoster(); ConnectionChanged?.Invoke(false, "主动断开"); Log("已断开连接"); });
        }
        /// <summary>Call on the Unity main thread every frame, even outside the home scene.</summary>
        public void Tick()
        {
            if (_disposed) return;
            string desired = IHomeSystem.sys == null ? "" : IHomeSystem.sys._channelId_k__BackingField.ToString();
            if (desired != _desiredChannel)
            {
                _desiredChannel = desired; _joinedChannel = "";
                Interlocked.Increment(ref _channelRevision); _retryAt = default;
                ResetRoster();
            }
            for (int i = 0; i < 256 && _main.TryDequeue(out var action); i++)
                try { action(); } catch (Exception e) { Log("事件处理失败：" + e.Message); }
            lock (_state)
            {
                if (!_disposed && !IsConnected && !IsConnecting && _connectTask.IsCompleted &&
                    _reconnectRemaining > 0 && DateTime.UtcNow >= _reconnectAt)
                {
                    _reconnectRemaining--;
                    Log($"正在重连（{ReconnectLimit - _reconnectRemaining}/{ReconnectLimit}）");
                    StartConnection(automatic: true);
                }
            }
            ChatClient? client = _client;
            if (client?.IsConnected != true || _channelBusy || DateTime.UtcNow < _retryAt || ChannelReady ||
                (desired.Length == 0 && client.Channels.Count == 0)) return;
            _channelBusy = true;
            long generation = _generation; int revision = ChannelRevision;
            CancellationToken token = _connection?.Token ?? default;
            _ = SyncChannel(client, desired, generation, revision, token);
        }
        private async Task SyncChannel(ChatClient client, string desired, long generation, int revision, CancellationToken token)
        {
            bool locked = false;
            try
            {
                await ChannelGate.WaitAsync(token).ConfigureAwait(false); locked = true;
                if (!Current(generation, client) || revision != ChannelRevision) return;
                foreach (string channel in client.Channels.ToArray())
                    if (channel != desired) await client.LeaveAsync(channel, token).ConfigureAwait(false);
                if (!Current(generation, client) || revision != ChannelRevision) return;
                IReadOnlyList<string> members = Array.Empty<string>();
                if (desired.Length > 0)
                {
                    if (!client.Channels.Contains(desired)) members = await client.JoinAsync(desired, token).ConfigureAwait(false);
                    else members = (await client.ListAsync(token).ConfigureAwait(false)).FirstOrDefault(c => c.Name == desired)?.Members ?? Array.Empty<string>();
                }
                Queue(generation, () =>
                {
                    if (!Current(generation, client) || revision != ChannelRevision) return;
                    _joinedChannel = desired;
                    _channelBusy = false;
                    RebuildRoster(members);
                    if (desired.Length > 0)
                    {
                        Log("已连接，昵称：" + client.Nick + "；同步频道：" + desired);
                        ConnectionChanged?.Invoke(true, "频道已同步"); ChannelBecameReady?.Invoke();
                    }
                });
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { Queue(generation, () => { if (revision == ChannelRevision) Log("频道同步失败：" + e.Message); }); }
            finally
            {
                if (locked) ChannelGate.Release();
                Queue(generation, () => { _channelBusy = false; _retryAt = DateTime.UtcNow.AddSeconds(revision == ChannelRevision ? 1 : 0); });
            }
        }
        public void RefreshRoster() { _joinedChannel = ""; _retryAt = default; }
        private static void ResetRoster() { if (NetPlayer.root != null) NetPlayer.Instance.reset(); }
        private static void RebuildRoster(IReadOnlyList<string> members)
        {
            if (NetPlayer.root == null) return;
            NetPlayer.Instance.reset();
            foreach (string member in members.Distinct())
            {
                var go = new GameObject(member); go.transform.SetParent(NetPlayer.root.transform);
                NetPlayer.Instance.players[member] = go;
                NetPlayer.Instance.FollowplayersList.TryAdd(member, new());
            }
        }
        public async void Send(string text)
        {
            var client = _client; long generation = _generation; int revision = ChannelRevision;
            if (client == null || !ChannelReady) { Log("频道尚未就绪，无法发送"); return; }
            CancellationToken token = _connection?.Token ?? new CancellationToken(true);
            try
            {
                await ChannelGate.WaitAsync(token).ConfigureAwait(false);
                try { if (Current(generation, client) && revision == ChannelRevision && ChannelReady) await client.SendAsync(_desiredChannel, text, token).ConfigureAwait(false); }
                finally { ChannelGate.Release(); }
            }
            catch (Exception e) { Queue(generation, () => Log("发送失败：" + e.Message)); }
        }
        // Compatibility: subscriptions are controlled exclusively by the game's current channel.
        public void Join(string channel) { Log("频道自动跟随游戏，无需手动加入"); }
        public void Leave(string channel) { Log("频道自动跟随游戏；使用 net disconnect 断开"); }
        public event Action<long, string, string>? Notification;
        public event Action<long, string>? ConnectionClosed;

        public async Task<string> RequestAsync(long connectionEpoch, string command, string fieldsJson, CancellationToken cancellationToken)
        {
            ChatClient client;
            CancellationToken lifetime;
            lock (_state)
            {
                if (_disposed || connectionEpoch != _generation || _client?.IsConnected != true)
                    throw new BusinessNetworkException("stale_connection", "连接已失效");
                client = _client;
                lifetime = _connection?.Token ?? new CancellationToken(true);
            }
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime);
            try
            {
                string result = await client.RequestRawAsync(command, fieldsJson, linked.Token).ConfigureAwait(false);
                lock (_state)
                    if (!Current(connectionEpoch, client)) throw new BusinessNetworkException("stale_connection", "连接已失效");
                return result;
            }
            catch (ChatException ex) { throw new BusinessNetworkException(ex.Code, ex.Message); }
        }

        public void Dispose()
        {
            lock (_state) { if (_disposed) return; _disposed = true; InvalidateConnection(); }
            while (_main.TryDequeue(out _)) { }
            MessageReceived = null; ChannelEvent = null; ConnectionChanged = null; ChannelBecameReady = null;
            Notification = null; ConnectionClosed = null;
        }
    }
}
