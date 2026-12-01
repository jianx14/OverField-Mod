using System.Collections.Concurrent;
using Chat.Client;
using MelonLoader;
using mod.st;
using ModLoader;
using UnityEngine;

namespace EmojiModule;
internal sealed class EmojiRuntime : IDisposable
{
    private readonly NetChater _network = NetChater.Instance;
    private readonly string _cacheRoot = Path.Combine(MelonLoader.Utils.MelonEnvironment.GameRootDirectory, "UserData", "EmojiModule");
    // Disk state is owned by the startup worker. Unity only sees published memory snapshots.
    private IReadOnlyList<EmojiStore.Item> _items = Array.Empty<EmojiStore.Item>();
    private Dictionary<string, byte[]> _resources = new();
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly Dictionary<string, (Texture2D Texture, Sprite Sprite)> _images = new();
    private readonly List<EmojiEnvelope> _pending = new();
    private NativeChatIntegration _native;
    private readonly CancellationTokenSource _life = new();
    private CancellationTokenSource _channelLife = new();
    private ChatClient? _client;
    private Action<EmojiMessage>? _handler;
    private Action<ChatMessage>? _textHandler;
    private EmojiTransport? _transport;
    private EmojiPrivateTransport? _privateTransport;
    private Action<string, string>? _privateHandler;
    private CancellationTokenSource _connectionLife = new();
    private int _connectionEpoch;
    private bool Connected => _client?.IsConnected == true && ReferenceEquals(_client, _network.Client);
    private void PostConnection(int epoch, Action action) => Post(() => { if (epoch == _connectionEpoch) action(); });
    private string _channel = "";
    private int _revision = -1, _epoch, _resourceStarted;
    private bool _busy;
    private volatile bool _disposed;
    private float _nextSend;
    private bool Ready => _network.ChannelReady && ReferenceEquals(_client, _network.Client);
    private NativeChatIntegration CreateNative() => new(() => _items, Send, GetSprite);
    public EmojiRuntime() => _native = CreateNative();
    public void Start()
    {
        if (Interlocked.Exchange(ref _resourceStarted, 1) != 0) return;
        _native.Start();
        string[] endpoints = LogicUpdater.Instance.ServerEndpoints?.ToArray() ?? Array.Empty<string>();
        var token = _life.Token;
        _ = Task.Run(() => SyncResourcesAsync(endpoints, token));
    }
    private static void Notice(string text) => MelonLogger.Msg("[Emoji] " + text);
    private void Post(Action action) { if (!_disposed) _queue.Enqueue(() => { if (!_disposed) action(); }); }
    private void Post(int epoch, Action action) => Post(() => { if (epoch == _epoch) action(); });
    public void Update()
    {
        if (_disposed) return;
        if (!ReferenceEquals(_client, _network.Client) || _revision != _network.ChannelRevision)
        {
            var previousClient = _client;
            Detach(); _epoch++; _channelLife.Cancel(); _channelLife.Dispose(); _channelLife = new();
            bool connectionChanged = !ReferenceEquals(previousClient, _network.Client);
            _busy = false;
            if (connectionChanged)
            {
                _connectionEpoch++; _connectionLife.Cancel(); _connectionLife.Dispose(); _connectionLife = new();
                _pending.Clear();
            }
            else _pending.RemoveAll(x => x.Scope != EmojiScope.Private);
            _native.Reset(connectionChanged);
            _client = _network.Client; _revision = _network.ChannelRevision; _channel = _network.DesiredChannel;
            if (connectionChanged)
            {
                _transport = _client == null ? null : new EmojiTransport(_client.SendEmojiAsync, _client.SendAsync);
                _privateTransport = _client == null ? null : new EmojiPrivateTransport(_client.RequestJsonAsync);
            }
            if (_client != null)
            {
                int epoch = _epoch;
                _handler = message =>
                {
                    EmojiTransport.TryDecodeNativeScope(message.Name, out var scope);
                    if (_queue.Count < 256) Post(epoch, () => Receive(new EmojiEnvelope(message.Channel, message.From, message.Hash, message.Name, scope)));
                };
                _textHandler = message =>
                {
                    if (!EmojiTransport.TryDecode(message.Text, out var hash, out var scope) || _queue.Count >= 256) return;
                    Post(epoch, () => Receive(new EmojiEnvelope(message.Channel, message.From, hash, "自定义表情", scope)));
                };
                _client.EmojiReceived += _handler;
                _client.MessageReceived += _textHandler;
                int connectionEpoch = _connectionEpoch;
                var subscribedClient = _client;
                _privateHandler = (command, json) =>
                {
                    if (_queue.Count < 256 && EmojiPrivateTransport.TryReceive(command, json, subscribedClient.Nick, out var message))
                        PostConnection(connectionEpoch, () => Receive(message!));
                };
                _client.JsonNotification += _privateHandler;
            }
        }
        for (int i = 0; i < 32 && _queue.TryDequeue(out var action); i++)
            try { action(); } catch (Exception ex) { Notice(ex.Message); }
    }
    private void Receive(EmojiEnvelope message)
    {
        if (!EmojiStore.ValidHash(message.Hash)) return;
        if (message.Scope == EmojiScope.Private) { if (!Connected) return; }
        else if (!Ready || message.Channel != _channel) return;
        var item = _items.FirstOrDefault(x => x.Hash == message.Hash);
        if (item != null && GetSprite(message.Hash) != null) { _native.Append(message with { Name = item.Name }); return; }
        if (_pending.Count >= 60) _pending.RemoveAt(0);
        _pending.Add(message); // May resolve when the one startup sync completes. Never initiates a download.
    }
    private async Task SyncResourcesAsync(string[] endpoints, CancellationToken token)
    {
        try
        {
            token.ThrowIfCancellationRequested();
            var store = new EmojiStore(_cacheRoot);
            var cached = new Dictionary<string, byte[]>();
            foreach (var item in store.Items)
            {
                token.ThrowIfCancellationRequested();
                if (store.Read(item.Hash) is { } bytes) cached.Add(item.Hash, bytes);
            }
            var local = store.Items.Where(x => cached.ContainsKey(x.Hash)).ToArray();
            Post(() => ApplyResources(local, cached));
            var catalog = await ResourceClient.GetCatalogAsync(endpoints, token).ConfigureAwait(false);
            var resources = new Dictionary<string, byte[]>();
            foreach (var item in catalog.Items)
            {
                token.ThrowIfCancellationRequested();
                byte[] bytes = cached.TryGetValue(item.Hash, out var value) ? value : await ResourceClient.GetImageAsync(catalog, item, token).ConfigureAwait(false);
                store.Cache(item.Hash, bytes);
                resources.Add(item.Hash, bytes);
            }
            var items = catalog.Items.Select(x => new EmojiStore.Item { Hash = x.Hash, Name = x.Name }).ToArray();
            token.ThrowIfCancellationRequested();
            store.ReplaceCatalog(items);
            Post(() =>
            {
                ApplyResources(items, resources);
                Notice("启动资源同步完成，共 " + items.Length + " 张；" + catalog.Endpoint + "；" + (catalog.StaticFiles ? "静态清单兼容模式" : "资源接口模式"));
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) { Post(() => Notice("启动资源同步失败，保留本地缓存：" + ex.Message)); }
    }
    private void ApplyResources(IReadOnlyList<EmojiStore.Item> items, Dictionary<string, byte[]> resources)
    {
        _items = items;
        // Keep startup-cache bytes for already displayed messages until unload. Publishing a
        // remote catalog must not reset channel history or destroy sprites used by native rows.
        var merged = new Dictionary<string, byte[]>(_resources);
        foreach (var entry in resources) merged[entry.Key] = entry.Value;
        _resources = merged;
        _native.Refresh();
        foreach (var message in _pending.ToArray())
            if (_resources.ContainsKey(message.Hash) && GetSprite(message.Hash) != null)
            {
                var name = _items.FirstOrDefault(x => x.Hash == message.Hash)?.Name ?? "自定义表情";
                _native.Append(message with { Name = name }); _pending.Remove(message);
            }
    }
    private void Send(string hash)
    {
        var item = _items.FirstOrDefault(x => x.Hash == hash); if (item == null) return;
        var destination = _native.CaptureDestination();
        if (destination.Scope == EmojiScope.Private)
        {
            if (!Connected || _privateTransport == null) { Notice("请先连接 mod 服务器"); return; }
            if (destination.PeerId <= 0 || string.IsNullOrWhiteSpace(destination.PeerNick)) { Notice("请先选择有效的私聊对象"); return; }
            if (_busy || Time.unscaledTime < _nextSend) return;
            if (GetSprite(hash) == null) { Notice("启动缓存中缺少此表情，请下次启动时同步资源"); return; }
            _busy = true; _nextSend = Time.unscaledTime + 1;
            _ = SendPrivateAsync(item, destination);
            return;
        }
        if (!Ready || _client == null || _transport == null) { Notice("请先连接 mod 服务器并进入频道"); return; }
        if (_busy || Time.unscaledTime < _nextSend) return;
        if (GetSprite(hash) == null) { Notice("启动缓存中缺少此表情，请下次启动时同步资源"); return; }
        var scope = destination.Scope; // Capture once before awaiting; tab switches cannot reroute the echo.
        _busy = true; _nextSend = Time.unscaledTime + 1;
        var transport = _transport; string from = _client.Nick ?? _network.Nick ?? "";
        string channel = _channel; int epoch = _epoch; var token = _channelLife.Token;
        _ = Run();
        async Task Run()
        {
            try
            {
                bool localEcho = await transport.SendAsync(channel, item.Hash, item.Name, token, scope).ConfigureAwait(false);
                Post(epoch, () =>
                {
                    _busy = false;
                    if (localEcho) Receive(new EmojiEnvelope(channel, from, item.Hash, item.Name, scope));
                    Notice("表情已发送：" + item.Name + (localEcho ? "（旧服务器兼容模式）" : ""));
                });
            }
            catch (OperationCanceledException) { Post(epoch, () => _busy = false); }
            catch (Exception e) { Post(epoch, () => { _busy = false; Notice("发送失败：" + e.Message); }); }
        }
    }
    private async Task SendPrivateAsync(EmojiStore.Item item, EmojiDestination destination)
    {
        var transport = _privateTransport!;
        string from = _client!.Nick ?? _network.Nick ?? "";
        int epoch = _connectionEpoch;
        var token = _connectionLife.Token;
        try
        {
            await transport.SendAsync(destination.PeerNick, item.Hash, token).ConfigureAwait(false);
            PostConnection(epoch, () =>
            {
                _busy = false;
                Receive(new EmojiEnvelope("", from, item.Hash, item.Name, EmojiScope.Private, destination.PeerId));
                Notice("已私聊发送给 " + destination.PeerNick + "：" + item.Name);
            });
        }
        catch (OperationCanceledException) { PostConnection(epoch, () => _busy = false); }
        catch (Exception e) { PostConnection(epoch, () => { _busy = false; Notice("私聊发送失败：" + e.Message); }); }
    }
    private Sprite? GetSprite(string hash)
    {
        if (_images.TryGetValue(hash, out var image))
        {
            if (image.Sprite != null && image.Texture != null) return image.Sprite;
            UnityEngine.Object.Destroy(image.Sprite); UnityEngine.Object.Destroy(image.Texture); _images.Remove(hash);
        }
        if (_images.Count >= 256 || !_resources.TryGetValue(hash, out var bytes)) return null;
        var texture = new Texture2D(2, 2) { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            if (!ImageConversion.LoadImage(texture, bytes, false) || texture.width > 512 || texture.height > 512) throw new InvalidDataException("无法解码表情图片");
            var sprite = Sprite.Create(texture, new Rect(0, 0, texture.width, texture.height), new Vector2(.5f, .5f));
            sprite.hideFlags = HideFlags.HideAndDontSave;
            _images.Add(hash, (texture, sprite)); return sprite;
        }
        catch { UnityEngine.Object.Destroy(texture); throw; }
    }
    private void ClearImages() { foreach (var image in _images.Values) { UnityEngine.Object.Destroy(image.Sprite); UnityEngine.Object.Destroy(image.Texture); } _images.Clear(); }
    private void Detach()
    {
        if (_client != null)
        {
            if (_handler != null) _client.EmojiReceived -= _handler;
            if (_textHandler != null) _client.MessageReceived -= _textHandler;
            if (_privateHandler != null) _client.JsonNotification -= _privateHandler;
        }
        _handler = null; _textHandler = null; _privateHandler = null;
    }
    public void Dispose()
    {
        if (_disposed) return; _disposed = true; Detach();
        _life.Cancel(); _life.Dispose(); _channelLife.Cancel(); _channelLife.Dispose();
        _connectionLife.Cancel(); _connectionLife.Dispose(); _native.Dispose();
        ClearImages(); _resources = new(); _items = Array.Empty<EmojiStore.Item>(); _pending.Clear(); while (_queue.TryDequeue(out _)) { }
    }
}
