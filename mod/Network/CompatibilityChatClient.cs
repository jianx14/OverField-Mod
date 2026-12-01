using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using Chat.Protocol;
using mod.Network;
using mod.st;

namespace Chat.Client
{
    /// <summary>Frozen typed compatibility API. This class never owns a socket or a Logic object.</summary>
    public sealed partial class ChatClient : IDisposable, IBusinessConnection
    {
        private readonly NetChater _owner;
        private readonly long _providerGeneration, _epoch;
        private int _invalid;
        private readonly CancellationTokenSource _lifetime = new();
        private string _serverJson = "";
        public ChatClient() : this(NetChater.Instance, long.MinValue, long.MinValue) { }
        internal ChatClient(NetChater owner, long providerGeneration, long epoch)
        { _owner = owner; _providerGeneration = providerGeneration; _epoch = epoch; }
        public TimeSpan RequestTimeout { get; set; } = TimeSpan.FromSeconds(10);
        public TimeSpan ConnectTimeout { get; set; } = TimeSpan.FromSeconds(5);
        public string? Nick { get; private set; }
        public IReadOnlyList<string> Channels { get; private set; } = Array.Empty<string>();
        public ServerInfo? Server { get; private set; }
        public bool LastListTruncated { get; private set; }
        public bool IsConnected => Volatile.Read(ref _invalid) == 0 && _owner.IsProxyCurrent(_providerGeneration, _epoch);
        public event Action<ChatMessage>? MessageReceived;
        public event Action<ChannelEventInfo>? ChannelEvent;
        public event Action<string>? Disconnected;
        internal bool Matches(long generation, long epoch) => _providerGeneration == generation && _epoch == epoch && Volatile.Read(ref _invalid) == 0;
        internal void UpdateMetadata(string? nick, IReadOnlyList<string> channels, string sessionId, string serverJson, bool truncated)
        {
            Nick = nick; Channels = new List<string>(channels).AsReadOnly(); SessionId = sessionId;
            LastListTruncated = truncated;
            if (!string.IsNullOrEmpty(serverJson) && _serverJson != serverJson)
            { SetServer(JsonValue.Parse(serverJson)); _serverJson = serverJson; }
        }
        private void SetServer(JsonValue p) => Server = new ServerInfo(
            p.GetString("server") ?? "unknown", p.GetString("version") ?? "?",
            ToInt32(p.GetInt64("heartbeat")), ToInt32(p.GetInt64("timeout")),
            ToInt32(p.GetInt64("handshakeTimeout")), p.GetString("defaultChannel") ?? "",
            ToInt32(p.GetInt64("maxLine")), ToInt32(p.GetInt64("maxText")));
        internal void Invalidate(string reason)
        {
            if (Interlocked.Exchange(ref _invalid, 1) != 0) return;
            try { _lifetime.Cancel(); } catch (AggregateException e) { System.Diagnostics.Debug.WriteLine(e.Message); }
            _gameRooms.Clear();
            Raise(Disconnected, reason);
            // Event sources must release collectible consumer delegates even if a module forgot to unsubscribe.
            MessageReceived = null; ChannelEvent = null; Disconnected = null;
            GameMessageReceived = null; GameRoomChanged = null; BoardMessageReceived = null; ScreenChanged = null; EmojiReceived = null; JsonNotification = null;
        }
        public void Dispose() => Invalidate("兼容客户端已释放");
        public Task ConnectAsync(string host, int port, string nick, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Use NetChater.ConnectAsync; compatibility clients cannot own connections");
        public Task ConnectAsync(string host, int port, string nick, CancellationToken cancellationToken, int nicknameRetryCount) =>
            ConnectAsync(host, port, nick, cancellationToken);
        public Task QuitAsync(string reason = "bye", CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (IsConnected) _owner.Disconnect();
            return Task.CompletedTask;
        }
        private async Task<JsonValue> RequestAsync(string command, List<(string Name, JsonValue Value)>? fields, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!IsConnected) throw new ChatException("stale_connection", "业务连接已失效");
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            request.CancelAfter(RequestTimeout);
            string reply;
            try
            {
                reply = await _owner.RequestAsync(_providerGeneration, _epoch, command,
                    JsonValue.Object((fields ?? new List<(string, JsonValue)>()).ToArray()).ToString(), request.Token).ConfigureAwait(false);
            }
            catch (BusinessNetworkException e) { throw new ChatException(e.Code, e.Message); }
            request.Token.ThrowIfCancellationRequested();
            if (!IsConnected) throw new ChatException("stale_connection", "忽略旧连接响应");
            JsonValue payload = JsonValue.Parse(reply);
            TrackGameReply(payload);
            return payload;
        }
        /// <summary>Extension path for module-local adapters; no new typed host methods are needed.</summary>
        public async Task<string> RequestJsonAsync(string command, string fieldsJson, CancellationToken token = default)
        {
            token.ThrowIfCancellationRequested();
            if (!IsConnected) throw new ChatException("stale_connection", "业务连接已失效");
            using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token);
            request.CancelAfter(RequestTimeout);
            string reply;
            try { reply = await _owner.RequestAsync(_providerGeneration, _epoch, command, fieldsJson, request.Token).ConfigureAwait(false); }
            catch (BusinessNetworkException e) { throw new ChatException(e.Code, e.Message); }
            request.Token.ThrowIfCancellationRequested();
            if (!IsConnected) throw new ChatException("stale_connection", "忽略旧连接响应");
            TrackGameReply(JsonValue.Parse(reply));
            return reply;
        }
        public event Action<string, string>? JsonNotification;
        internal void Notify(string command, string json)
        {
            if (!IsConnected) return;
            JsonValue p = JsonValue.Parse(json);
            switch (command)
            {
                case "EMOJIMSG": HandleEmojiLine(p); break;
                case "SCREENMSG": HandleScreenLine(p); break;
                case "BOARDMSG": HandleBoardLine(p); break;
                case Wire.CmdWelcome: SetServer(p); break;
                case Wire.CmdGameMessage:
                case Wire.CmdGameEvent: HandleGameLine(command, p); break;
                case Wire.CmdOk: TrackGameReply(p); break;
                case Wire.CmdMsg:
                    Raise(MessageReceived, new ChatMessage(p.GetString("channel") ?? "", p.GetString("from") ?? "", p.GetString("text") ?? "", ParseTimestamp(p))); break;
                case Wire.CmdEvent:
                    Raise(ChannelEvent, new ChannelEventInfo(p.GetString("type") ?? "", p.GetString("channel") ?? "", p.GetString("nick") ?? "", ParseTimestamp(p), p.GetString("reason"))); break;
            }
            var raw = JsonNotification;
            if (raw != null)
                foreach (Action<string, string> handler in raw.GetInvocationList())
                    try { handler(command, json); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        public async Task<IReadOnlyList<string>> JoinAsync(string channel, CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(Wire.CmdJoin, new List<(string, JsonValue)> { ("channel", channel) }, cancellationToken).ConfigureAwait(false);
            Channels = MergeChannel(Channels, reply.GetString("channel") ?? channel);
            LastListTruncated = reply.GetBoolean("membersTruncated") ?? false;
            return reply.GetStringArray("members");
        }
        public async Task<IReadOnlyList<string>> LeaveAsync(string channel, CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(Wire.CmdLeave, new List<(string, JsonValue)> { ("channel", channel) }, cancellationToken).ConfigureAwait(false);
            string name = reply.GetString("channel") ?? channel;
            var remaining = new List<string>();
            foreach (var item in Channels) if (!string.Equals(item, name, StringComparison.OrdinalIgnoreCase)) remaining.Add(item);
            Channels = remaining.AsReadOnly(); LastListTruncated = reply.GetBoolean("membersTruncated") ?? false;
            return reply.GetStringArray("members");
        }
        public async Task<int> SendAsync(string channel, string text, CancellationToken cancellationToken = default)
        {
            if (Server != null && Server.MaxTextChars > 0 && text != null && text.Length > Server.MaxTextChars)
                throw new ChatException("bad_text", "消息超过服务器正文上限");
            var reply = await RequestAsync(Wire.CmdMsg, new List<(string, JsonValue)> { ("channel", channel), ("text", text) }, cancellationToken).ConfigureAwait(false);
            return ToInt32(reply.GetInt64("delivered"));
        }
        public async Task<ChannelInfo[]> ListAsync(CancellationToken cancellationToken = default)
        {
            var reply = await RequestAsync(Wire.CmdList, null, cancellationToken).ConfigureAwait(false);
            var result = new List<ChannelInfo>();
            bool truncated = reply.GetBoolean("truncated") ?? false;
            if (reply.TryGetProperty("channels", out var channels) && channels.Kind == JsonKind.Array)
                foreach (var item in channels.Items)
                {
                    bool memberTruncated = item.GetBoolean("membersTruncated") ?? false;
                    truncated |= memberTruncated;
                    result.Add(new ChannelInfo(item.GetString("name") ?? "?", ToInt32(item.GetInt64("count")), item.GetStringArray("members"), memberTruncated));
                }
            LastListTruncated = truncated;
            return result.ToArray();
        }
        public async Task<string> PingAsync(CancellationToken cancellationToken = default)
        { await RequestAsync(Wire.CmdPing, null, cancellationToken).ConfigureAwait(false); return "PONG"; }
        private static void Raise<T>(Action<T>? handlers, T value)
        {
            if (handlers == null) return;
            foreach (Action<T> handler in handlers.GetInvocationList())
                try { handler(value); } catch (Exception e) { System.Diagnostics.Debug.WriteLine(e.Message); }
        }
        private static int ToInt32(long? value) => value.HasValue ? (int)value.Value : 0;
        private static DateTimeOffset ParseTimestamp(JsonValue p) =>
            DateTimeOffset.TryParse(p.GetString("ts"), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var parsed) ? parsed : DateTimeOffset.UtcNow;
        private static IReadOnlyList<string> MergeChannel(IReadOnlyList<string> channels, string channel)
        {
            foreach (var item in channels) if (string.Equals(item, channel, StringComparison.OrdinalIgnoreCase)) return channels;
            var result = new List<string>(channels) { channel }; return result.AsReadOnly();
        }
    }
}
