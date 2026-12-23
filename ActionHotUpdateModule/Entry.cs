using HarmonyLib;
using MelonLoader;
using MelonLoader.Utils;
using ModLoader;
using UnityEngine;
using mod;
using mod.st;

namespace ActionHotUpdateModule;

public sealed class Entry : ILogic
{
    private const double SyncIntervalSeconds = 60;
    private const string PreviewClipId = "dont_forget_me_01";
    private static Entry? _current;
    private readonly LemonAction _late;
    private HarmonyLib.Harmony? _harmony;
    private bool _subscribed;
    private ActionLibrary? _bundled;
    private ActionLibrary? _localOverride;
    private RemoteActions? _remote;
    private ActionLibrary? _library;
    private CancellationTokenSource? _syncLifetime;
    private Task<(RemoteActions? Catalog, string? Error)>? _syncTask;
    private double _nextSync;
    private bool _reportSync;
    private bool _syncFailed;
    private ActionClip? _clip;
    private CharacterPose? _pose;
    private double _started;
    private int _frames;
    private MovementCancel? _movement;
    private readonly ActionPresence _presence = new();
    private FollowInteraction? _interaction;
    private SharedPlayback? _playback;
    private string? _shareScope;
    private string? _shareHash;
    private float _lastFollowTime;
    private readonly Dictionary<long, PeerPose> _peers = new();
    private readonly HashSet<long> _activePeers = new();
    private long _nextFollowError;

    private sealed record PeerPose(SharedPlayback Playback, CharacterPose Pose);

    public Entry() => _late = LateUpdate;

    public string Name => "ActionHotUpdateModule";
    public string Version => typeof(Entry).Assembly.GetName().Version!.ToString(3);

    private static string ActionDirectory => Path.Combine(MelonEnvironment.UserDataDirectory, "Action");
    private static string ActionsPath => Path.Combine(ActionDirectory, "actions.json");
    private static string RemoteCachePath => Path.Combine(ActionDirectory, "actions.cache.json");

    public void OnLoad()
    {
        try
        {
            _bundled = ReadBundled();
            var cache = File.Exists(RemoteCachePath) ? RemoteCachePath : Path.Combine(LogicUpdater.Instance.CacheDir, "action-resources-v2.json");
            if (File.Exists(cache))
            {
                try { _remote = RemoteActions.ReadCache(cache); }
                catch (Exception ex) { MelonLogger.Warning($"[Action] 忽略无效的远程动作缓存：{ex.Message}"); }
            }
            SelectLibrary();
            try
            {
                Directory.CreateDirectory(ActionDirectory);
                var oldOverride = Path.Combine(Path.GetDirectoryName(typeof(Core).Assembly.Location)!, "ActionHotUpdate", "actions.json");
                if (!File.Exists(ActionsPath) && File.Exists(oldOverride))
                    File.Move(oldOverride, ActionsPath);
                Reload();
            }
            catch (Exception ex) { MelonLogger.Warning($"[Action] 无法迁移或读取本地动作：{ex.Message}"); }
            _harmony = new HarmonyLib.Harmony($"com.local.overfield.action.{Guid.NewGuid():N}");
            _harmony.Patch(AccessTools.DeclaredMethod(typeof(MsgUI), "OnCommandSubmit", new[] { typeof(string) }),
                prefix: new HarmonyMethod(typeof(Entry), nameof(CommandPrefix)));
            MelonEvents.OnLateUpdate.Subscribe(_late);
            _subscribed = true;
            TipMsgCore.Tip_actions += OnLocalMessage;
            _syncLifetime = new CancellationTokenSource();
            _current = this;
            try { _interaction = new FollowInteraction(CanFollow, Follow, Report); }
            catch (Exception ex) { MelonLogger.Warning($"[Action] 无法创建动作跟随按钮：{ex.Message}"); }
            StartSync();
            MelonLogger.Msg($"[Action] 已加载 v{Version}，按 F8 试播 {PreviewClipId} 或停止动作，输入 ~action list 查看动作");
        }
        catch
        {
            OnUnload();
            throw;
        }
    }

    public void OnUpdate()
    {
        // Restore before this frame's native animation starts so poses never accumulate.
        _pose?.Restore();
        foreach (var peer in _peers.Values) peer.Pose.Restore();
        CompleteSync();
        if (Time.unscaledTimeAsDouble >= _nextSync) StartSync();
    }

    public void OnUnload()
    {
        if (ReferenceEquals(_current, this)) _current = null;
        TipMsgCore.Tip_actions -= OnLocalMessage;
        _syncLifetime?.Cancel();
        _syncLifetime?.Dispose();
        _syncLifetime = null;
        _syncTask = null;
        try
        {
            if (_subscribed) MelonEvents.OnLateUpdate.Unsubscribe(_late);
        }
        finally
        {
            _subscribed = false;
            try { _harmony?.UnpatchSelf(); }
            finally
            {
                _harmony = null;
                Stop();
                _interaction?.Dispose();
                _interaction = null;
                _presence.Dispose();
                ClearPeers();
                _library = null;
            }
        }
    }

    private static ActionLibrary ReadBundled()
    {
        using var stream = typeof(Entry).Assembly.GetManifestResourceStream("ActionHotUpdateModule.actions.json")
            ?? throw new InvalidDataException("缺少内置动作资源");
        return ActionLibrary.Read(stream, allowEmpty: true);
    }

    private void Reload()
    {
        // Parse into a fresh snapshot. A bad/partial edit leaves both the catalog and current clip intact.
        if (File.Exists(ActionsPath))
        {
            using var stream = File.OpenRead(ActionsPath);
            _localOverride = ActionLibrary.Read(stream);
        }
        else _localOverride = null;
        SelectLibrary();
    }

    private void SelectLibrary() => _library = (_localOverride ??
        (_remote == null ? _bundled! : _bundled!.WithOverlay(_remote.Library))).WithoutRetiredPresets();

    private string CatalogSource => _localOverride != null ? "本地覆盖" : _remote != null ? "服务器目录" : "内置目录";
    private string CatalogList() => string.Join(", ", _library!.Clips.Select(clip => clip.DisplayName));

    private void OnLocalMessage(string name, string message)
    {
        if (name == TipMsgCore.i?.mainplayername &&
            (string.Equals(message?.Trim(), "up", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(message?.Trim(), "update", StringComparison.OrdinalIgnoreCase)))
            StartSync();
    }

    private void StartSync(bool report = false)
    {
        if (_syncLifetime == null) return;
        _reportSync |= report;
        if (_syncTask != null) return;
        _nextSync = Time.unscaledTimeAsDouble + SyncIntervalSeconds;
        var endpoints = LogicUpdater.Instance.ServerEndpoints?.ToArray() ?? Array.Empty<string>();
        var current = _remote;
        var token = _syncLifetime.Token;
        _syncTask = Task.Run(() => RemoteActions.FetchAsync(endpoints, current, token));
    }

    private void CompleteSync()
    {
        if (_syncTask is not { IsCompleted: true } task) return;
        _syncTask = null;
        bool report = _reportSync;
        _reportSync = false;
        var (catalog, error) = task.GetAwaiter().GetResult();
        if (catalog == null)
        {
            if (error == null) return;
            string message = $"同步动作失败，保留{CatalogSource}：{error}";
            if (report) Report(message);
            else if (!_syncFailed) MelonLogger.Warning("[Action] " + message);
            _syncFailed = true;
            return;
        }

        _syncFailed = false;
        bool changed = _remote?.Hash != catalog.Hash;
        if (changed)
        {
            _remote = catalog;
            SelectLibrary();
        }
        if (changed || !File.Exists(RemoteCachePath))
        {
            try { catalog.SaveCache(RemoteCachePath); }
            catch (Exception ex) { MelonLogger.Warning($"[Action] 保存动作缓存失败：{ex.Message}"); }
        }

        if (changed || report)
        {
            string message = $"服务器动作{(changed ? "已同步" : "已是最新")}，当前{CatalogSource}：{CatalogList()}";
            if (report) Report(message);
            else MelonLogger.Msg("[Action] " + message);
        }
    }

    private void Play(string id)
    {
        if (_library == null || !_library.TryGet(id, out var clip))
            throw new ArgumentException("找不到该动作，输入 ~action list 查看");
        Begin(clip, null);
        Report($"播放 {clip.DisplayName}（{clip.Duration:0.##} 秒）{_pose!.BindingSummary}");
    }

    private void Begin(ActionClip clip, SharedPlayback? playback)
    {
        _pose?.Restore();
        var pose = CharacterPose.Bind(clip);
        var movement = MovementCancel.Capture();
        var scope = ScenePlayers.TryGetLocal(out _, out string localScope) ? localScope : null;
        if (playback != null && scope == null) throw new InvalidOperationException("场景尚未加载完成");
        Stop();
        _pose = pose;
        _clip = clip;
        _started = Time.unscaledTimeAsDouble;
        _frames = 0;
        _movement = movement;
        _shareScope = scope;
        _shareHash = _remote?.Library.TryGet(clip.Id, out var sharedClip) == true && ReferenceEquals(clip, sharedClip)
            ? _remote.Hash : null;
        _playback = playback;
        _lastFollowTime = 0;
    }

    private bool TryGetSharedClip(SharedPlayback playback, out ActionClip clip)
    {
        clip = null!;
        return _remote?.Hash == playback.ResourceHash &&
            _remote.Library.TryGet(playback.ActionId, out clip) && _presence.ServerTime is long now &&
            now >= playback.StartedAtUtcMs && now < playback.StartedAtUtcMs + clip.Duration * 1000;
    }

    private bool CanFollow(long actorId) => _playback?.LeaderId != actorId &&
        _presence.TryGet(actorId, out var playback) && playback.LeaderId == null && TryGetSharedClip(playback, out _);

    private void Follow(long actorId, string name)
    {
        if (!CanFollow(actorId) || !_presence.TryGet(actorId, out var playback) || !TryGetSharedClip(playback, out var clip))
            return;
        Begin(clip, playback with { LeaderId = actorId });
        Report($"正在跟随 {name} 的动作 {clip.DisplayName}，移动即可退出");
    }

    private bool HasLeader(SharedPlayback follower) => follower.LeaderId is long source &&
        _presence.TryGet(source, out var leader) && leader.LeaderId == null &&
        leader.ActionId == follower.ActionId && leader.ResourceHash == follower.ResourceHash &&
        leader.StartedAtUtcMs == follower.StartedAtUtcMs;

    private void UpdateSharedActions()
    {
        string? scope = ScenePlayers.TryGetLocal(out var local, out string resolvedScope) ? resolvedScope : null;
        if (_shareScope != null && _shareScope != scope) Stop();
        if (_clip != null && _shareScope == null) _shareScope = scope;
        bool canShare = _clip != null && scope != null &&
            _shareHash != null && _shareHash == _remote?.Hash;
        if (canShare && _playback == null && _presence.ServerTime is long now)
        {
            long elapsed = (long)((Time.unscaledTimeAsDouble - _started) * 1000);
            _playback = new SharedPlayback(_clip!.Id, _shareHash!, now - elapsed, null);
        }
        _presence.Update(NetChater.Instance.Connection, scope, scope == null ? 0 : local.Id, canShare ? _playback : null);
        _interaction?.Update();
    }

    private void ReportStatus()
    {
        bool ready = ScenePlayers.TryGetLocal(out var local, out var scope);
        var peers = 0;
        var resourcesMissing = 0;
        var unitsMissing = 0;
        float nearest = float.PositiveInfinity;
        float height = 0;
        foreach (var (id, playback) in _presence.Players)
        {
            if (!ready || id == local.Id) continue;
            peers++;
            if (_remote?.Hash != playback.ResourceHash || !_remote.Library.TryGet(playback.ActionId, out _))
                resourcesMissing++;
            if (!ScenePlayers.TryGetRemote(id, out var peer))
            {
                unitsMissing++;
                continue;
            }
            if (!CanFollow(id)) continue;
            var delta = peer.Unit.transform.position - local.Unit.transform.position;
            float distance = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
            if (distance >= nearest) continue;
            nearest = distance;
            height = Math.Abs(delta.y);
        }
        var distanceText = float.IsFinite(nearest) ? $"{nearest:0.0} 米（高差 {height:0.0} 米）" : "无";
        var localState = _clip == null ? "空闲" : $"播放 {_clip.Id}，骨骼写入 {_frames} 帧，" +
            (_shareHash == null || _shareHash != _remote?.Hash ? "仅本地播放" :
                _playback != null && _presence.TryGet(local.Id, out var shared) && shared == _playback ? "服务端已收到" : "等待发布回执");
        Report($"v{Version} {localState}；房间 {(ready ? scope : "未就绪")}；联机 {_presence.RelayStatus}；" +
            $"远端状态 {peers}，资源不匹配 {resourcesMissing}，角色未匹配 {unitsMissing}，已绑定 {_activePeers.Count}；" +
            $"最近可跟随距离 {distanceText}，按钮 {(_interaction?.IsRegistered == true ? "已注册" : "未注册")}");
    }

    private void UpdatePeerPoses()
    {
        _activePeers.Clear();
        foreach (var (id, playback) in _presence.Players)
        {
            if ((playback.LeaderId.HasValue && !HasLeader(playback)) || !TryGetSharedClip(playback, out var clip) ||
                !ScenePlayers.TryGetRemote(id, out var peer) || _presence.ServerTime is not long now) continue;
            try
            {
                if (!_peers.TryGetValue(id, out var binding) || binding.Playback != playback || !binding.Pose.IsCurrent(peer.Unit))
                {
                    binding?.Pose.Restore();
                    _peers[id] = binding = new PeerPose(playback, CharacterPose.Bind(clip, peer.Unit));
                }
                float time = Math.Max(0f, (now - playback.StartedAtUtcMs) / 1000f);
                binding.Pose.Restore();
                binding.Pose.Apply(time, clip.Weight(time));
                _activePeers.Add(id);
            }
            catch (Exception ex) { ReportFollowError(ex); }
        }
        if (_activePeers.Count == _peers.Count) return;
        foreach (var id in _peers.Keys.Where(id => !_activePeers.Contains(id)).ToArray())
        {
            _peers[id].Pose.Restore();
            _peers.Remove(id);
        }
    }

    private void ClearPeers()
    {
        foreach (var peer in _peers.Values) peer.Pose.Restore();
        _peers.Clear();
    }

    private void ReportFollowError(Exception ex)
    {
        long now = Environment.TickCount64;
        if (now < _nextFollowError) return;
        _nextFollowError = now + 5000;
        MelonLogger.Warning($"[Action] 跟随动作更新失败：{ex.Message}");
    }

    private void LateUpdate()
    {
        if (Input.GetKeyDown(KeyCode.F8) && !MovementCancel.HasFocusedInput())
        {
            try
            {
                if (_clip == null) Play(PreviewClipId);
                else StopAndReport();
            }
            catch (Exception ex) { Report($"无法试播：{ex.Message}"); }
        }
        try
        {
            UpdateSharedActions();
            UpdatePeerPoses();
        }
        catch (Exception ex)
        {
            ClearPeers();
            ReportFollowError(ex);
        }
        if (_clip == null || _pose == null) return;
        try
        {
            if (!_pose.IsCurrent())
            {
                Stop();
                Report("角色或场景已变更，已停止动作");
                return;
            }
            if (_movement?.ShouldCancel() == true)
            {
                Stop();
                Report("已移动，动作取消");
                return;
            }
            float time = (float)(Time.unscaledTimeAsDouble - _started);
            if (_playback is { LeaderId: not null } followed)
            {
                if (!HasLeader(followed) || !TryGetSharedClip(followed, out _) || _presence.ServerTime is not long now)
                {
                    Stop();
                    Report("跟随动作已结束");
                    return;
                }
                time = _lastFollowTime = Math.Max(_lastFollowTime, (now - followed.StartedAtUtcMs) / 1000f);
            }
            if (time >= _clip.Duration)
            {
                string id = _clip.Id;
                string corrections = _pose.CorrectionSummary;
                Stop();
                MelonLogger.Msg($"[Action] {id} 已结束，骨骼写入 {_frames} 帧{corrections}");
                return;
            }
            _pose.Restore();
            if (_pose.Apply(time, _clip.Weight(time))) _frames++;
        }
        catch (Exception ex)
        {
            Stop();
            Report($"动作已停止：{ex.Message}");
        }
    }

    private void Stop()
    {
        var pose = _pose;
        _pose = null;
        _clip = null;
        _movement = null;
        _playback = null;
        _shareScope = null;
        _shareHash = null;
        pose?.Restore();
    }

    private void StopAndReport()
    {
        Stop();
        Report("已停止动作");
    }

    private void Command(string[] parts)
    {
        string sub = parts.Length > 1 ? parts[1].ToLowerInvariant() : "help";
        switch (sub, parts.Length)
        {
            case ("play", 3):
                Play(parts[2]);
                break;
            case ("stop", 2):
                StopAndReport();
                break;
            case ("reload", 2):
                Reload();
                StartSync();
                Report($"已重读{CatalogSource}：{CatalogList()}");
                break;
            case ("sync", 2):
                StartSync(report: true);
                Report("正在检查服务器动作");
                break;
            case ("list", 2):
                Report($"可用动作（{CatalogSource}）：{CatalogList()}");
                break;
            case ("status", 2):
                ReportStatus();
                break;
            default:
                Report("~action list | play <动作ID> | stop | reload | sync | status");
                break;
        }
    }

    private static bool CommandPrefix(string __0, UnityEngine.UI.InputField ____inputField)
    {
        var entry = _current;
        if (entry == null || string.IsNullOrWhiteSpace(__0)) return true;
        var parts = __0.Split((char[]?)null, 4, StringSplitOptions.RemoveEmptyEntries);
        if (!parts[0].Equals("~action", StringComparison.OrdinalIgnoreCase)) return true;
        try { entry.Command(parts); }
        catch (Exception ex) { Report($"指令失败：{ex.Message}"); }
        if (____inputField != null)
        {
            ____inputField.text = string.Empty;
            ____inputField.ActivateInputField();
        }
        return false;
    }

    private static void Report(string message)
    {
        MelonLogger.Msg("[Action] " + message);
        try { MsgUI.i?.Log("[Action] " + message); }
        catch (Exception ex) { MelonLogger.Warning("[Action] 本地面板反馈失败：" + ex.Message); }
    }
}
