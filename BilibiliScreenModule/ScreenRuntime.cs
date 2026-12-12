using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using Chat.Client;
using MelonLoader;
using mod;
using mod.st;
using UnityEngine;

namespace BilibiliScreenModule;
internal sealed partial class ScreenRuntime : IDisposable
{
    private readonly NetChater _network = NetChater.Instance;
    private readonly ConcurrentQueue<Action> _queue = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly WorldScreen _screen = new();
    private readonly LocalBilibiliAuth _auth;
    public ScreenRuntime()
    {
        BilibiliPaths.Configure(
            () => MelonLoader.Utils.MelonEnvironment.GameRootDirectory,
            () => System.IO.Path.GetDirectoryName(Application.dataPath),
            () => AppContext.BaseDirectory,
            () => System.IO.Path.GetDirectoryName(Environment.ProcessPath));
        _auth = new LocalBilibiliAuth(BilibiliPaths.Root);
    }
    private bool _loading, _cacheFallback, _seekIndexRequested;
    private int _streamDriftSamples;
    private float _streamProgressAt;
    private double _streamPosition;
    private ChatClient? _client;
    private Action<ScreenSnapshot>? _handler;
    private ScreenSnapshot? _state;
    private BilibiliSource? _source;
    private LiveSource? _live;
    private bool _liveInput;
    private int _liveAttempts;
    private float _liveRetryAt;
    private bool IsLive => _state?.LiveRoomId > 0;
    private CancellationTokenSource? _resolve;
    private int _channelRevision = -1, _epoch, _videoEpoch;
    private volatile bool _disposed;
    private bool _busy, _visible, _opened, _firstSync, _unsupported, _frameReported;
    private string _channel = "", _videoKey = "", _input = "", _seek = "0", _notice = "通过模组动作或 bili 打开共看控制；进入频道后创建屏幕";
    private float _pollAt, _receivedAt, _syncAt, _volume = .7f, _brightness = 1f;
    private readonly TimelineInteraction _timeline = new();
    private int _timelineControl;
    private bool _advanced, _autoPlaylist;
    private readonly PlaylistPlayback _playlistPlayback = new();
    private int PlaylistIndex => CurrentPlaylistIndex;
    private void AdvancePlaylist() => StepPlaylist(1);
    private double KnownDuration => IsLive ? 0 : TimelineInteraction.ValidDuration(_source?.DurationSeconds ?? 0) is var metadata && metadata > 0
        ? metadata : _source?.IsStreaming == true ? 0 : TimelineInteraction.ValidDuration(_screen.Duration);
    private void CancelTimeline()
    {
        _timeline.Cancel();
        if (_timelineControl != 0 && GUIUtility.hotControl == _timelineControl) GUIUtility.hotControl = 0;
        _timelineControl = 0;
    }
    private void Seek(double seconds)
    {
        if (IsLive) { Notice("直播不支持进度跳转；恢复播放将回到直播前沿"); return; }
        if (!Owner || _state == null) { Notice("共享跳转仅拥有者可用"); return; }
        long milliseconds = TimelineInteraction.Milliseconds(seconds, KnownDuration);
        int generation = _videoEpoch;
        Send((c, ch, t) => c.SeekScreenAsync(ch, milliseconds, t), () =>
        {
            if (generation == _videoEpoch) RequestSeekIndex("跳转已同步，正在生成完整缓存与跳转索引");
        });
    }
    private double _positionAtReceipt;
    private int _quality = 32;
    private string _qualityInfo = "尚未加载 · 默认优先480p";
    private void ChangeQuality(int quality)
    {
        if (_quality == quality) return;
        _quality = quality;
        _qualityInfo = "正在切换至 " + BilibiliSource.QualityLabel(quality);
        if (_state?.Exists == true && _state.Bvid.Length > 0) Resolve(_state.Bvid, _state.Page);
    }
    private bool Ready => _network.ChannelReady && ReferenceEquals(_client, _network.Client);
    private bool Owner => Ready && _state?.Exists == true && _state.OwnerId == _client?.SessionId;

    public void Start()
    {
        if (typeof(ChatClient).GetMethod("SetScreenLiveAsync") == null || typeof(ChatClient).GetMethod("ResizeScreenAsync") == null || typeof(ScreenSnapshot).GetProperty("LiveRoomId") == null)
            throw new InvalidOperationException("屏幕同步缩放版需要更新宿主 mod.dll 并重启游戏，同时部署1.3.0-screen-size频道服务器；仅热更新模块不足以升级协议");
        _auth.Reload();
        StartPlaylist();
        TipMsgCore.Tip_actions += OnChat;
        MelonEvents.OnGUI.Subscribe(Draw);
        Notice(_notice);
    }
    private void Notice(string text) { _notice = text; MelonLogger.Msg("[BilibiliScreen] " + text); }
    private void Enqueue(int epoch, Action action)
    {
        if (_disposed || _queue.Count >= 256) return;
        _queue.Enqueue(() => { if (!_disposed && epoch == _epoch) action(); });
    }
    private void OnChat(string name, string text)
    {
        if (_disposed || TipMsgCore.i == null || name != TipMsgCore.i.mainplayername) return;
        var value = (text ?? "").Trim().TrimStart('.');
        if (value == "bili" || value.StartsWith("bili ", StringComparison.Ordinal)) Command(value);
    }
    public void Update()
    {
        if (_disposed) return;
        for (int i = 0; i < 16 && _metadataQueue.TryDequeue(out var metadataAction); i++)
            try { metadataAction(); } catch (Exception e) { _metadataBusy = false; _playlistStatus = e.Message; }
        if (!Application.isFocused) CancelWindowDrag();
        if (!ReferenceEquals(_client, _network.Client) || _channelRevision != _network.ChannelRevision)
        {
            Detach(); _epoch++; ResetPlaylistChannel(); ResetVideo(); _state = null; _busy = false; _unsupported = false;
            _channelRevision = _network.ChannelRevision; _channel = _network.DesiredChannel;
            _client = _network.Client;
            if (_client != null)
            {
                int epoch = _epoch;
                _handler = s => Enqueue(epoch, () => Apply(s));
                _client.ScreenChanged += _handler;
            }
            _pollAt = 0;
        }
        for (int i = 0; i < 64 && _queue.TryDequeue(out var action); i++)
            try { action(); } catch (Exception e) { Notice(e.Message); }
        if (!Ready)
        {
            if (_state != null) { ResetVideo(); _state = null; }
        }
        else if (!_unsupported && !_busy && !_timeline.Active && Time.unscaledTime >= _pollAt)
        {
            _pollAt = Time.unscaledTime + 5;
            Send((c, channel, token) => c.RequestScreenSnapshotAsync(channel, token));
        }
        if (IsLive)
        {
            UpdateLive();
            if (_visible && Input.GetKeyDown(KeyCode.Escape)) Hide();
            return;
        }
        if (_opened && _source?.IsStreaming == true && _source.StreamError != null)
            CompleteLocalCache("渐进缓存中断，正在切换完整缓存");
        if (_opened && _screen.Error != null)
        {
            if (_source?.CanCompleteCache == true) CompleteLocalCache("本机读取媒体失败，正在完整缓存并切换本地文件播放");
            else { _opened = false; _screen.Stop(); Notice(_screen.Error); }
        }
        if (_state?.Exists == true && _opened)
        {
            if (_screen.Prepared && Time.unscaledTime >= _syncAt)
            {
                _syncAt = Time.unscaledTime + 1;
                if (_source?.IsStreaming == true)
                {
                    if (!_state.IsPlaying || Math.Abs(_screen.Position - _streamPosition) > .05)
                    { _streamPosition = _screen.Position; _streamProgressAt = Time.unscaledTime; }
                    if (_screen.HasFrame && Math.Abs(TargetPosition - _screen.Position) > 5) _streamDriftSamples++;
                    else _streamDriftSamples = 0;
                    if (_streamDriftSamples >= 3 || (_state.IsPlaying && Time.unscaledTime - _streamProgressAt > 30))
                    { CompleteLocalCache("正在生成可跳转缓存，以对齐频道进度"); return; }
                }
                _screen.Sync(TargetPosition, _state.IsPlaying, _firstSync);
                if (_firstSync) Notice(_state.IsPlaying ? (_screen.HasFrame ? "已输出视频帧；播放进度已同步" : "播放进度已同步，等待本机解码首帧…") : "已同步暂停；视频由本机直连 B站");
                if (_screen.HasFrame && !_frameReported)
                {
                    _frameReported = true;
                    Notice("本机已输出视频帧；视频由本机直连 B站");
                }
                _firstSync = false;
            }
            else if (!_screen.Prepared && !_screen.Preparing)
            {
                if (_source?.CanCompleteCache == true) CompleteLocalCache("媒体准备超时，正在完整缓存并切换本地文件播放");
                else { _opened = false; Notice("视频准备失败或超过 30 秒；可点“重试视频”。B站登录限制、地区限制或当前编码可能不支持。"); }
            }
        }
        int playlistIndex = PlaylistIndex;
        if (_autoPlaylist && !_timeline.Active && _playlistPlayback.TryAdvance(_videoKey + ":queue:" + PlaylistIndex, Owner, _state?.IsPlaying == true,
            _busy, _loading || !_opened, _screen.HasFrame, KnownDuration, TargetPosition, _screen.Position,
            playlistIndex >= 0 && playlistIndex + 1 < ActivePlaylist.Count)) AdvancePlaylist();
        if (_timeline.Active && (!Application.isFocused || !Owner || !_timeline.Validate(Owner, KnownDuration, _videoEpoch))) CancelTimeline();
        if (_visible && Input.GetKeyDown(KeyCode.Escape)) Hide();
    }
    private double TargetPosition => Math.Max(0, _positionAtReceipt + (_state?.IsPlaying == true ? Time.unscaledTime - _receivedAt : 0));
    private void Apply(ScreenSnapshot state)
    {
        if (!Ready || state.Channel != _channel || (_state != null &&
            (state.Version < _state.Version || (state.Version == _state.Version && state.ServerTimeMs < _state.ServerTimeMs)))) return;
        // Only a changed timeline forces a seek. Play/pause and placement updates
        // must not flush decoder buffers merely because the snapshot version changed.
        double transit = Math.Clamp((DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - state.ServerTimeMs) / 1000d, 0, 2);
        double position = state.PositionMs / 1000d + (state.IsPlaying ? transit : 0);
        bool changedTimeline = _state?.Exists == true && state.Exists && state.Bvid == _state.Bvid && state.Page == _state.Page
            && state.Version != _state.Version && Math.Abs(position - TargetPosition) > .75;
        if (_state == null || changedTimeline) _firstSync = true;
        if (changedTimeline && !IsLive) RequestSeekIndex("频道进度已跳转，正在生成完整缓存与跳转索引");
        bool wasPlaying = _state?.IsPlaying == true;
        if (_state?.OwnerId != state.OwnerId) { _autoPlaylist = false; _playlistPlayback.Reset(); }
        if (_state?.Placement?.Width != state.Placement?.Width && state.Placement != null)
            _screenWidthInput = state.Placement.Width.ToString("0.##", CultureInfo.InvariantCulture);
        ObservePlaylistState(state);
        _state = state;
        MatchPlaylistCursor();
        _receivedAt = Time.unscaledTime;
        _positionAtReceipt = position;
        if (!state.Exists) { ResetVideo(); return; }
        var p = state.Placement!;
        if (!_screen.Exists) _videoKey = ""; // Scene unload may destroy the native object before the channel changes.
        _screen.Place((float)p.X, (float)p.Y, (float)p.Z, (float)p.Yaw, (float)p.Width);
        _screen.SetVolume(_volume);
        _screen.SetBrightness(_brightness);
        string key = IsLive ? "live:" + state.LiveRoomId : state.Bvid + ":" + state.Page;
        if (_videoKey != key)
        {
            ResetSource(); _videoKey = key; _liveAttempts = 0;
            if (IsLive) { _autoPlaylist = false; if (state.IsPlaying) ResolveLive(state.LiveRoomId); }
            else if (state.Bvid.Length > 0) Resolve(state.Bvid, state.Page);
        }
        else if (IsLive && wasPlaying != state.IsPlaying)
        {
            ResetSource(); _liveAttempts = 0;
            if (state.IsPlaying) ResolveLive(state.LiveRoomId);
            else Notice("频道已停看直播；恢复播放将重新连接直播前沿");
        }
    }
    private void ResolveLive(long room)
    {
        ResetSource();
        int epoch = _epoch, generation = _videoEpoch;
        var source = _live = new LiveSource();
        _loading = true;
        var cancellation = _resolve = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = cancellation.Token;
        Notice("正在由本机连接 B站直播间 " + room);
        _ = Task.Run(async () =>
        {
            try
            {
                string url = await source.ResolveCompatibleAsync(room, token);
                Enqueue(epoch, () =>
                {
                    if (generation != _videoEpoch) return;
                    try
                    {
                        _screen.Open(url, true); _opened = true; _frameReported = false;
                        _loading = false;
                        _streamPosition = 0; _streamProgressAt = Time.unscaledTime;
                        _qualityInfo = "直播 AVC · 完整MP4分段兼容";
                        Notice("直播连接中：" + source.Title + "；兼容缓冲会增加延迟");
                    }
                    catch { ScheduleLiveRetry("本机直播播放器打开失败"); }
                });
            }
            catch (Exception e)
            {
                Enqueue(epoch, () => { if (generation == _videoEpoch) ScheduleLiveRetry(e is OperationCanceledException ? "直播连接超时" : e.Message); });
            }
        });
    }
    private void ScheduleLiveRetry(string reason)
    {
        ResetSource();
        _liveAttempts++;
        if (_liveAttempts <= 3)
        {
            int delay = 5 * (1 << (_liveAttempts - 1));
            _liveRetryAt = Time.unscaledTime + delay;
            Notice(reason + $"；{delay}秒后重连（{_liveAttempts}/3）");
        }
        else Notice(reason + "；自动重连已停止，可点重连直播手动重试");
    }
    private void UpdateLive()
    {
        if (_state?.IsPlaying != true) return;
        if (_liveRetryAt > 0 && Time.unscaledTime >= _liveRetryAt) { ResolveLive(_state.LiveRoomId); return; }
        if (_loading || !_opened) return;
        if (_live?.Error != null || _screen.Error != null) { ScheduleLiveRetry(_live?.Error ?? _screen.Error!); return; }
        if (!_screen.Prepared)
        {
            if (!_screen.Preparing) ScheduleLiveRetry("本机直播解码准备超时");
            return;
        }
        try
        {
            if (!_screen.LiveSegmentQueued && _live?.TryTakeNext(out string next) == true)
                _screen.QueueLiveSegment(next);
            if (_screen.Ended)
            {
                if (_screen.AdvanceLiveSegment())
                {
                    _streamPosition = 0; _streamProgressAt = Time.unscaledTime;
                }
                else if (Time.unscaledTime - _streamProgressAt > 30) ScheduleLiveRetry("直播分段等待超过30秒");
                return;
            }
        }
        catch { ScheduleLiveRetry("本机直播分段切换失败"); return; }
        _screen.Sync(0, true);
        if (Math.Abs(_screen.Position - _streamPosition) > .05)
        { _streamPosition = _screen.Position; _streamProgressAt = Time.unscaledTime; }
        if (_screen.HasFrame && !_frameReported) { _frameReported = true; Notice("正在直播：" + _live?.Title + "；视频由本机直连 B站"); }
        if (Time.unscaledTime - _streamProgressAt > 30) ScheduleLiveRetry("直播30秒无新画面");
    }
    private void Resolve(string bvid, int page)
    {
        ResetSource();
        int epoch = _epoch, videoEpoch = _videoEpoch, quality = _quality;
        var source = _source = new BilibiliSource();
        source.SetSession(_auth.Current ?? "");
        _loading = true;
        var cancellation = _resolve = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        var token = cancellation.Token;
        Notice("正在由本机获取 B站视频…");
        _ = Task.Run(async () =>
        {
            try
            {
                string url = await source.ResolveAsync(bvid, page, token, quality);
                Enqueue(epoch, () =>
                {
                    if (videoEpoch != _videoEpoch) return;
                    _loading = false;
                    OpenResolved(source, url, quality);
                    Notice(source.PlaybackMode + "；" + source.Status + "；屏幕准备中");
                });
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested) Enqueue(epoch, () => { if (videoEpoch == _videoEpoch) { _loading = false; Notice("B站视频请求或预缓存超时，请稍后重试"); } });
            }
            catch (Exception e) { Enqueue(epoch, () => { if (videoEpoch == _videoEpoch) { _loading = false; Notice("视频获取失败：" + e.Message); } }); }
        });
    }
    private void OpenResolved(BilibiliSource source, string url, int quality)
    {
        _screen.Open(source.GetPlaybackUrl(url), source.IsStreaming); _opened = true; _firstSync = true; _frameReported = false;
        _streamDriftSamples = 0; _streamPosition = 0; _streamProgressAt = Time.unscaledTime;
        _qualityInfo = "请求 " + BilibiliSource.QualityLabel(quality) + " · 实际 " + BilibiliSource.QualityLabel(source.ActualQuality)
            + (source.IsStreaming ? " · 流式DASH" : source.PlaybackMode == "DashLocal" ? " · DASH" : " · MP4");
        if (_seekIndexRequested && source.IsStreaming) CompleteLocalCache("已跳转，正在生成完整缓存与跳转索引");
    }
    private void RequestSeekIndex(string reason)
    {
        _seekIndexRequested = true;
        if (_opened) CompleteLocalCache(reason);
    }
    private void CompleteLocalCache(string reason)
    {
        if (_cacheFallback || _source?.CanCompleteCache != true || _resolve == null) return;
        var source = _source;
        int epoch = _epoch, videoEpoch = _videoEpoch, quality = _quality;
        var token = _resolve.Token;
        _cacheFallback = true; _loading = true; _opened = false; _screen.Stop(); Notice(reason);
        _ = Task.Run(async () =>
        {
            try
            {
                string url = await source.CompleteCacheAsync(token);
                Enqueue(epoch, () =>
                {
                    if (videoEpoch != _videoEpoch) return;
                    _cacheFallback = false; _loading = false;
                    OpenResolved(source, url, quality);
                    Notice("完整缓存已就绪，正在恢复并对齐频道进度");
                });
            }
            catch (OperationCanceledException)
            {
                if (!token.IsCancellationRequested) Enqueue(epoch, () =>
                { if (videoEpoch == _videoEpoch) { ResetSource(); Notice("完整缓存等待超时，可重试视频"); } });
            }
            catch (Exception ex)
            {
                string failure = BilibiliSource.FailureSummary(ex);
                Enqueue(epoch, () =>
                { if (videoEpoch == _videoEpoch) { ResetSource(); Notice("完整缓存回退失败：" + failure + "；可点重试视频"); } });
            }
        });
    }
    private void ReloadLocalAuth(bool forget)
    {
        if (forget) _auth.Forget(); else _auth.Reload();
        Notice(_auth.Status);
        if (_state?.Exists == true && _state.Bvid.Length > 0) Resolve(_state.Bvid, _state.Page);
    }
    private void OpenLocalAuthFolder()
    {
        try
        {
            string folder = BilibiliPaths.DataDirectory ?? throw new InvalidOperationException("本机媒体目录不可用");
            System.IO.Directory.CreateDirectory(folder);
            var start = new System.Diagnostics.ProcessStartInfo("explorer.exe") { UseShellExecute = false };
            start.ArgumentList.Add(folder);
            System.Diagnostics.Process.Start(start)?.Dispose();
            Notice("将本机 SESSDATA 放入该目录的 session.txt，再点导入；不要粘贴到游戏聊天");
        }
        catch { Notice("无法打开授权目录；请查看模块说明中的本地授权步骤"); }
    }
    private void Send(Func<ChatClient, string, CancellationToken, Task<ScreenSnapshot>> operation, Action? completed = null, Action? failed = null)
    {
        if (!Ready || _client == null) { Notice("请先连接频道服务器并进入游戏频道"); return; }
        if (_unsupported) { Notice("频道服务器未升级 SCREEN 协议；请更新服务器并重新连接频道"); return; }
        if (_busy) { Notice("上一条屏幕操作尚未完成，请稍后"); return; }
        _busy = true;
        int epoch = _epoch; var client = _client; string channel = _channel; var token = _lifetime.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                var state = await operation(client, channel, token);
                Enqueue(epoch, () => { _busy = false; Apply(state); completed?.Invoke(); });
            }
            catch (OperationCanceledException)
            {
                Enqueue(epoch, () => { _busy = false; failed?.Invoke(); Notice("屏幕操作已取消，可重试"); });
            }
            catch (Chat.Protocol.ChatException e) when (e.Code == "unknown_command")
            {
                Enqueue(epoch, () => { _busy = false; failed?.Invoke(); _unsupported = true; Notice("频道服务器未升级 SCREEN 协议；请更新服务器并重新连接频道"); });
            }
            catch (Exception e) { Enqueue(epoch, () => { _busy = false; failed?.Invoke(); Notice("屏幕操作失败：" + e.Message); }); }
        });
    }
    public void Show() { if (!_disposed) _visible = true; }
    public void Hide() { CancelTimeline(); CancelWindowDrag(); _visible = false; }

    internal void Command(string command)
    {
        try
        {
            var p = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length == 1) { Show(); return; }
            string verb = p[1].ToLowerInvariant();
            if ((verb == "video" || verb == "play" || verb == "pause" || verb == "seek" || verb == "remove") && !Owner)
                throw new InvalidOperationException("共享播放控制仅拥有者可用");
            switch (verb)
            {
                case "create":
                    var player = TipMsgCore.i?.mainplayer;
                    if (player == null) throw new InvalidOperationException("请先进入世界");
                    var forward = player.transform.forward; forward.y = 0; forward.Normalize();
                    var pos = player.transform.position + forward * 4 + Vector3.up * 2;
                    var placement = new ScreenPlacement(pos.x, pos.y, pos.z, Quaternion.LookRotation(forward).eulerAngles.y, 4);
                    Send((c, ch, t) => c.CreateScreenAsync(ch, placement, t)); break;
                case "video":
                    if (p.Length < 3) throw new ArgumentException("bili video BV号或B站视频链接 [分P]");
                    string bvid = ParseBvid(p[2]);
                    int page = p.Length > 3 ? int.Parse(p[3], CultureInfo.InvariantCulture) : ParsePage(p[2]);
                    SelectPlaylistVideo(bvid, page, -1, false); break;
                case "live":
                    if (p.Length < 3) throw new ArgumentException("bili live 直播间号或直播间链接");
                    long room = LiveRoomInput.Parse(p[2]);
                    Send((c, ch, t) => c.SetScreenLiveAsync(ch, room, t)); break;
                case "play": Send((c, ch, t) => c.PlayScreenAsync(ch, t)); break;
                case "pause": Send((c, ch, t) => c.PauseScreenAsync(ch, t)); break;
                case "seek":
                    double seconds = double.Parse(p[2], CultureInfo.InvariantCulture);
                    if (!double.IsFinite(seconds) || seconds < 0 || seconds > 86400) throw new ArgumentException("进度须为 0–86400 秒");
                    Seek(seconds); break;
                case "size":
                    if (p.Length != 3) throw new ArgumentException("bili size 屏幕宽度（0.1–100米），例如 bili size 6");
                    ResizeScreen(double.Parse(p[2], CultureInfo.InvariantCulture)); break;
                case "remove": Send((c, ch, t) => c.RemoveScreenAsync(ch, t)); break;
                case "retry":
                    _playlistPlayback.Reset(); _liveAttempts = 0;
                    if (IsLive) { if (_state!.IsPlaying) ResolveLive(_state.LiveRoomId); else Notice("频道已停看；由拥有者恢复播放后重连"); }
                    else if (_state?.Exists == true && _state.Bvid.Length > 0) Resolve(_state.Bvid, _state.Page);
                    break;
                default: Notice("bili create | video BV号 [分P] | live 房间号 | play | pause | seek 秒 | size 宽度 | remove | retry"); break;
            }
        }
        catch (Exception e) { Notice("操作无效：" + e.Message); }
    }
    internal static string ParseBvid(string input)
    {
        if (Regex.IsMatch(input, "^BV[0-9A-Za-z]{10}$")) return input;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            (uri.Host == "bilibili.com" || uri.Host.EndsWith(".bilibili.com", StringComparison.OrdinalIgnoreCase)))
        {
            var match = Regex.Match(uri.AbsolutePath, @"^/video/(BV[0-9A-Za-z]{10})/?$");
            if (match.Success) return match.Groups[1].Value;
        }
        throw new ArgumentException("请输入 BV号或 https://www.bilibili.com/video/BV… 链接（短链请先展开）");
    }
    private static int ParsePage(string input)
    {
        var match = Regex.Match(input, @"[?&]p=(\d+)(?:&|$)");
        return match.Success ? int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture) : 1;
    }
    // UI resources are created lazily inside OnGUI; no owned textures to unload.
    private GUIStyle? _panelTitle, _panelText, _panelMuted, _panelWrap, _panelButton, _panelInput, _panelTag, _panelToggle;
    private static readonly Color PanelAccent = new(.20f, .84f, .90f, 1);
    private static readonly Color PanelCard = new(.085f, .11f, .15f, 1);
    private static readonly int[] PanelQualities = { 16, 32, 64, 80 };
    private static readonly string[] PanelQualityLabels = { "360p", "480p", "720p", "1080p" };

    private void EnsurePanelStyles()
    {
        if (_panelTitle != null) return;
        var text = new Color(.91f, .95f, .98f, 1);
        var muted = new Color(.59f, .68f, .76f, 1);
        _panelTitle = new GUIStyle(GUI.skin.label) { fontSize = 23, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleLeft };
        _panelTitle.normal.textColor = text;
        _panelText = new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleLeft, clipping = TextClipping.Clip };
        _panelText.normal.textColor = text;
        _panelToggle = new GUIStyle(GUI.skin.toggle) { fontSize = 16, alignment = TextAnchor.MiddleLeft };
        _panelToggle.normal.textColor = _panelToggle.hover.textColor = _panelToggle.active.textColor = text;
        _panelToggle.onNormal.textColor = _panelToggle.onHover.textColor = _panelToggle.onActive.textColor = PanelAccent;
        _panelMuted = new GUIStyle(_panelText) { fontSize = 14 };
        _panelMuted.normal.textColor = muted;
        _panelWrap = new GUIStyle(_panelMuted) { wordWrap = true, alignment = TextAnchor.UpperLeft };
        _panelButton = new GUIStyle(GUI.skin.button) { fontSize = 16, alignment = TextAnchor.MiddleCenter };
        _panelButton.normal.textColor = text;
        _panelButton.hover.textColor = Color.white;
        _panelButton.active.textColor = Color.white;
        _panelInput = new GUIStyle(GUI.skin.textField) { fontSize = 16, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(10, 10, 4, 4) };
        _panelInput.normal.textColor = text;
        _panelInput.focused.textColor = Color.white;
        _panelTag = new GUIStyle(_panelMuted) { alignment = TextAnchor.MiddleCenter };
        _panelTag.normal.textColor = PanelAccent;
    }

    private static void PanelFill(Rect rect, Color color)
    {
        var previous = GUI.color;
        try { GUI.color = color; GUI.DrawTexture(rect, Texture2D.whiteTexture); }
        finally { GUI.color = previous; }
    }

    private bool PanelButton(Rect rect, string text, bool accent = false)
    {
        var previous = GUI.backgroundColor;
        try
        {
            GUI.backgroundColor = accent ? PanelAccent : new Color(.30f, .38f, .47f, 1);
            return GUI.Button(rect, text, _panelButton!);
        }
        finally { GUI.backgroundColor = previous; }
    }

    private static string PanelTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0) return "--:--";
        long value = (long)Math.Min(seconds, 86400 * 365);
        return value >= 3600 ? $"{value / 3600}:{value / 60 % 60:00}:{value % 60:00}" : $"{value / 60:00}:{value % 60:00}";
    }

    private void DrawTimeline(Rect rect, double duration, double position, bool enabled)
    {
        int id = GUIUtility.GetControlID(0x42494c49, FocusType.Passive);
        var ev = Event.current;
        if (_timeline.Active && (!_timeline.Validate(Owner, duration, _videoEpoch) || GUIUtility.hotControl != id)) CancelTimeline();
        double Fraction() => (ev.mousePosition.x - rect.x) / rect.width;
        if (ev.type == EventType.MouseDown && ev.button == 0 && rect.Contains(ev.mousePosition) && enabled)
        {
            if (_timeline.Begin(Owner, duration, _videoEpoch, Fraction()))
            { _timelineControl = id; GUIUtility.hotControl = id; ev.Use(); }
        }
        else if (_timeline.Active && GUIUtility.hotControl == id)
        {
            if (ev.type == EventType.MouseDrag) { _timeline.Update(Fraction()); ev.Use(); }
            else if (ev.rawType == EventType.MouseUp && ev.button == 0)
            {
                _timeline.Update(Fraction());
                bool release = _timeline.Release(Owner, duration, _videoEpoch, out long milliseconds);
                CancelTimeline(); ev.Use();
                if (release && enabled) Seek(milliseconds / 1000d);
            }
            else if (ev.type == EventType.KeyDown && ev.keyCode == KeyCode.Escape) { Hide(); ev.Use(); }
        }
        double shown = _timeline.Active ? _timeline.PreviewSeconds : position;
        float fraction = duration > 0 ? (float)Math.Clamp(shown / duration, 0, 1) : 0;
        PanelFill(new Rect(rect.x, rect.y + 9, rect.width, 6), new Color(.17f, .22f, .28f, 1));
        if (duration > 0)
        {
            PanelFill(new Rect(rect.x, rect.y + 9, rect.width * fraction, 6), enabled ? PanelAccent : Color.gray);
            PanelFill(new Rect(rect.x + rect.width * fraction - 4, rect.y + 4, 8, 16), enabled ? PanelAccent : Color.gray);
        }
    }

    private void Draw()
    {
        if (_disposed || !_visible) return;
        var savedColor = GUI.color;
        var savedBackground = GUI.backgroundColor;
        var savedContent = GUI.contentColor;
        var savedEnabled = GUI.enabled;
        var savedMatrix = GUI.matrix;
        try
        {
            EnsurePanelStyles();
            GUI.color = GUI.backgroundColor = GUI.contentColor = Color.white;
            float width = _compact ? 360 : 640;
            float height = _compact ? 124 : !_playlistPage && !_episodePage && _advanced ? 866 : 724;
            var window = _compact ? _miniWindow : _panelWindow;
            window.Layout(Screen.width, Screen.height, width, height, _panelScale);
            GUI.matrix = Matrix4x4.identity;
            DrawWindowDrag(window);
            float scale = window.Scale;
            GUI.matrix = Matrix4x4.TRS(new Vector3(window.Left, window.Top, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            PanelFill(new Rect(0, 0, width, height), new Color(.045f, .06f, .085f, 1));
            PanelFill(new Rect(0, 0, width, 3), PanelAccent);
            if (_compact) { DrawCompactPanel(savedEnabled); return; }
            GUI.Label(new Rect(20, 12, 400, 34), "B站共看屏幕 · 可拖动", _panelTitle!);
            if (PanelButton(new Rect(20, 48, 128, 26), "播放控制", !_playlistPage && !_episodePage)) SwitchPlaylistPage(false);
            if (PanelButton(new Rect(156, 48, 140, 26), "本机播放列表", _playlistPage)) SwitchPlaylistPage(true);
            if (PanelButton(new Rect(304, 48, 128, 26), "合集选集", _episodePage)) OpenEpisodePage();
            if (PanelButton(new Rect(448, 20, 78, 30), "浮窗")) ToggleCompact();
            if (PanelButton(new Rect(536, 20, 84, 30), "关闭")) Hide();

            bool exists = _state?.Exists == true;
            bool hasVideo = exists && (!string.IsNullOrEmpty(_state!.Bvid) || IsLive);
            bool control = savedEnabled && Owner && !_busy && !_unsupported && hasVideo;
            string connection = !Ready ? "未连接频道" : _unsupported ? "服务器需升级" : "频道：" + _channel;
            PanelFill(new Rect(20, 78, 600, 34), PanelCard);
            GUI.Label(new Rect(30, 80, 360, 30), connection, _panelText!);
            GUI.Label(new Rect(400, 80, 210, 30), !exists ? "暂无屏幕" : Owner ? "拥有者 · 可共享控制" : "访客 · 时间轴只读", _panelTag!);

            if (_playlistPage) { DrawPlaylistPage(savedEnabled, height); return; }
            if (_episodePage) { DrawEpisodePage(savedEnabled, height); return; }
            PanelFill(new Rect(20, 120, 600, 112), PanelCard);
            GUI.Label(new Rect(32, 126, 460, 24), exists ? CurrentMediaTitle : "视频源 · 在面前创建世界屏幕", _panelText!);
            GUI.enabled = savedEnabled && Ready && !_unsupported && !_busy && (!exists || Owner);
            if (PanelButton(new Rect(504, 126, 104, 25), exists ? "移除屏幕" : "创建屏幕")) Command(exists ? "bili remove" : "bili create");
            GUI.enabled = savedEnabled && Owner && !_busy && !_unsupported;
            _liveInput = GUI.Toggle(new Rect(32, 156, 76, 32), _liveInput, "直播", _panelButton!);
            _input = GUI.TextField(new Rect(116, 156, 376, 32), _input, 256, _panelInput!);
            if (PanelButton(new Rect(502, 156, 106, 32), _liveInput ? "观看直播" : "设置视频", true)) Command((_liveInput ? "bili live " : "bili video ") + _input);
            GUI.enabled = savedEnabled;
            DrawPlaylistNavigation(savedEnabled, control);

            PanelFill(new Rect(20, 240, 600, 150), PanelCard);
            double duration = KnownDuration;
            double position = _timeline.Active ? _timeline.PreviewSeconds : TimelineInteraction.ClampSeconds(TargetPosition, duration);
            GUI.Label(new Rect(32, 246, 250, 25), IsLive ? "直播 · 实时画面" : _timeline.Active ? "松开同步跳转 · 预览" : "频道时间轴", _panelText!);
            GUI.Label(new Rect(366, 246, 242, 25), IsLive ? (_state?.IsPlaying == true ? "LIVE · 各玩家延迟可能不同" : "频道已停看") : PanelTime(position) + " / " + (duration > 0 ? PanelTime(duration) : "时长未知"), _panelText!);
            DrawTimeline(new Rect(32, 276, 576, 24), duration, position, control && !IsLive);
            GUI.enabled = control;
            if (PanelButton(new Rect(32, 307, 116, 34), IsLive ? (_state?.IsPlaying == true ? "停看直播" : "继续直播") : _state?.IsPlaying == true ? "暂停" : "播放", true)) Command(_state?.IsPlaying == true ? "bili pause" : "bili play");
            GUI.enabled = control && !IsLive;
            if (PanelButton(new Rect(156, 307, 64, 34), "−10秒")) Seek(TargetPosition - 10);
            if (PanelButton(new Rect(228, 307, 64, 34), "+10秒")) Seek(TargetPosition + 10);
            _seek = GUI.TextField(new Rect(310, 307, 110, 34), _seek, 12, _panelInput!);
            if (PanelButton(new Rect(428, 307, 180, 34), "跳转到指定秒")) Command("bili seek " + _seek);
            GUI.enabled = savedEnabled;
            GUI.Label(new Rect(32, 351, 576, 28), IsLive ? "停看会断开本机直播；继续时回到直播前沿，不支持回看和跳转。" : !Owner ? "访客可查看进度；共享控制由拥有者操作。" : duration <= 0 ? "时长未知：可手输秒数跳转，暂不启用拖动。" : "拖动或点击轨道，松开后同步全频道；缓冲时会生成跳转索引。", _panelMuted!);

            PanelFill(new Rect(20, 398, 600, 88), PanelCard);
            GUI.Label(new Rect(32, 405, 224, 28), _volume <= 1 ? $"本机音量  {Mathf.RoundToInt(_volume * 100)}%" : _screen.NoDistanceAttenuation ? "本机音量  100%" : $"100% + 增强{Mathf.RoundToInt((_volume - 1) * 100)}%", _panelText!);
            float volume = GUI.HorizontalSlider(new Rect(266, 416, 172, 18), _volume, 0, 2);
            if (volume != _volume) { _volume = volume; _screen.SetVolume(_volume); }
            bool noAttenuation = GUI.Toggle(new Rect(454, 405, 154, 28), _screen.NoDistanceAttenuation, "无距离衰减", _panelToggle!);
            if (noAttenuation != _screen.NoDistanceAttenuation) _screen.SetNoDistanceAttenuation(noAttenuation);
            GUI.Label(new Rect(32, 444, 180, 28), $"本机亮度  {Mathf.RoundToInt(_brightness * 100)}%", _panelText!);
            GUI.enabled = savedEnabled && _screen.BrightnessSupported;
            float brightness = GUI.HorizontalSlider(new Rect(230, 454, 280, 18), _brightness, .25f, 2f);
            if (brightness != _brightness) { _brightness = brightness; _screen.SetBrightness(_brightness); }
            if (PanelButton(new Rect(526, 443, 82, 28), "重置")) { _brightness = 1; _screen.SetBrightness(1); }
            GUI.enabled = savedEnabled;

            PanelFill(new Rect(20, 494, 600, 88), PanelCard);
            GUI.Label(new Rect(32, 500, 576, 24), "本机画质 · " + _qualityInfo, _panelMuted!);
            GUI.enabled = savedEnabled && hasVideo && !IsLive;
            for (int i = 0; i < PanelQualities.Length; i++)
                if (PanelButton(new Rect(32 + i * 98, 531, 90, 30), PanelQualityLabels[i], _quality == PanelQualities[i])) ChangeQuality(PanelQualities[i]);
            GUI.enabled = savedEnabled && hasVideo;
            if (PanelButton(new Rect(432, 531, 176, 30), _loading ? "取消连接" : IsLive ? "重连直播" : "重试视频"))
            {
                if (_loading) { ResetSource(); Notice("已取消本机缓存；点重试视频可重新下载"); }
                else Command("bili retry");
            }
            GUI.enabled = savedEnabled;
            if (PanelButton(new Rect(20, 590, 364, 28), (_advanced ? "▾" : "▸") + " 本地授权与高级")) { CancelTimeline(); CancelWindowDrag(); _advanced = !_advanced; }
            if (PanelButton(new Rect(392, 590, 40, 28), "−")) ChangePanelScale(-.125f);
            GUI.Label(new Rect(434, 590, 70, 28), Mathf.RoundToInt(scale * 100) + "%", _panelTag!);
            if (PanelButton(new Rect(506, 590, 40, 28), "+")) ChangePanelScale(.125f);
            if (PanelButton(new Rect(554, 590, 66, 28), "居中")) { CancelTimeline(); CancelWindowDrag(); window.Center(); }
            DrawScreenSize(savedEnabled);
            if (_advanced)
            {
                PanelFill(new Rect(20, 676, 600, 138), PanelCard);
                GUI.Label(new Rect(32, 758, 180, 40), _auth.Status, _panelWrap!);
                if (PanelButton(new Rect(32, 684, 180, 28), "打开授权目录")) OpenLocalAuthFolder();
                if (PanelButton(new Rect(222, 684, 180, 28), "导入本地授权")) ReloadLocalAuth(false);
                if (PanelButton(new Rect(412, 684, 196, 28), "清除本地授权")) ReloadLocalAuth(true);
                GUI.enabled = savedEnabled && _source?.IsStreaming == true && !_loading;
                if (PanelButton(new Rect(32, 720, 180, 28), "生成完整缓存")) CompleteLocalCache("正在切换完整缓存播放");
                GUI.enabled = savedEnabled;
                GUI.Label(new Rect(222, 719, 386, 86), _screen.VideoInfo + "；高清需本机 FFmpeg；授权仅用于本机请求。", _panelWrap!);
            }
            string status = IsLive ? _notice : (_loading || _source?.IsStreaming == true) ? (_source?.Status ?? "正在解析…") : _notice;
            GUI.Label(new Rect(24, height - 46, 592, 44), status, _panelWrap!);
        }
        finally
        {
            GUI.matrix = savedMatrix;
            GUI.color = savedColor;
            GUI.backgroundColor = savedBackground;
            GUI.contentColor = savedContent;
            GUI.enabled = savedEnabled;
        }
    }
    private void ResetSource()
    {
        CancelTimeline();
        _videoEpoch++; _opened = false; _loading = false; _cacheFallback = false; _frameReported = false; _seekIndexRequested = false;
        _streamDriftSamples = 0; _screen.Stop();
        _resolve?.Cancel(); _resolve?.Dispose(); _resolve = null;
        _source?.Dispose(); _source = null;
        _live?.Dispose(); _live = null; _liveRetryAt = 0;
    }
    private void ResetVideo() { ResetSource(); _videoKey = ""; _screen.Dispose(); }
    private void Detach() { if (_client != null) _client.ScreenChanged -= _handler; _client = null; _handler = null; }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true; _epoch++;
        TipMsgCore.Tip_actions -= OnChat; MelonEvents.OnGUI.Unsubscribe(Draw);
        CancelWindowDrag(); _lifetime.Cancel(); _metadata?.Dispose(); Detach(); ResetVideo(); _lifetime.Dispose();
        while (_metadataQueue.TryDequeue(out _)) { }
        while (_queue.TryDequeue(out _)) { }
    }
}
