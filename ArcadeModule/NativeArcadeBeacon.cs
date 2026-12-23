using HarmonyLib;
using Il2Cpp;
using Il2CppInutan;
using mod;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.SceneManagement;

namespace ArcadeModule;

/// <summary>Original beacon visuals and interaction UI; custom objects never submit native MP actions.</summary>
internal sealed class NativeArcadeBeacon : IDisposable
{
    static NativeArcadeBeacon? _current;
    readonly Dictionary<string, NativeArcadeBeacon> _remotes = new();
    readonly bool _child;
    readonly HarmonyLib.Harmony _patches = new("arcade.module.beacon");
    readonly Action<JObject> _publish;
    readonly Action<string> _join;
    readonly Action _open, _leave;
    readonly Action<string> _view, _start;
    readonly Action<string> _notice;
    readonly List<UnityAction> _callbacks = new();
    readonly NativeArcadeCarryUI _carryUI = new();
    readonly Dictionary<int, (HomeGridEntry entry, bool active, bool renderer)> _gridVisibility = new();
    bool _showingGrid;
    static int _nativeRecycleCalls;
    OnlineTeamBeacon? _item;
    JObject? _state;
    string _match = "", _self = "", _host = "", _scene = "";
    bool _own, _placing, _disposed, _diagnostic, _settingButtons, _initializing, _forwardingInteraction, _publishingDisabled, _removing;
    internal static void Verify(string action, string path)
    {
        var c = _current ?? throw new InvalidOperationException("Beacon bridge not installed");
        var report = new JObject { ["action"] = action };
        try
        {
            if (action == "host" || action == "remote")
            {
                if (!c._diagnostic && c._item != null) throw new InvalidOperationException("Live beacon already active");
                c.Clear(); c._diagnostic = true;
                var player = TipMsgCore.i.mainplayer;
                var p = player.transform.position + player.transform.forward * 2;
                c.Apply(new JObject { ["exists"] = true, ["matchId"] = "local-probe", ["hostId"] = "host", ["phase"] = "lobby",
                    ["beacon"] = new JObject { ["scene"] = SceneManager.GetActiveScene().name, ["ownerId"] = PlayerSystem.Instance.MainPlayerID,
                    ["placed"] = true, ["x"] = p.x, ["y"] = p.y, ["z"] = p.z, ["yaw"] = 0 } }, action == "host" ? "host" : "observer");
            }
            if (action == "put" || action == "pick" || action == "interaction" || action == "enter" || action == "exit" || action == "buttons")
                if (!c._diagnostic) throw new InvalidOperationException("Mutating probes require a diagnostic beacon");
            if (action == "hud")
                UIMgr.Instance.OpenPanel<ePanelID>(ePanelID.UI_Root_OnlineTeamBeacon, Array.Empty<Il2CppSystem.Object>());
            if (action == "put") report["putAccepted"] = c.Put();
            if (action == "pick") c.Pick();
            if (action == "live-system-put-no-grid")
            {
                if (c._diagnostic || !c._own || c._item?.stat != CarryStat.HasPickedUp)
                    throw new InvalidOperationException("No carried owned live beacon");
                IPlacementGridSystem.SetCurrentGrid(0);
                report["gridBeforePut"] = IPlacementGridSystem.currentGrid != null;
                report["previewBeforePut"] = c._item.transform.position.ToString();
                report["putAccepted"] = OnlineTeamSystem.Instance.PutDown();
            }
            if (action == "live-pick")
            {
                if (c._diagnostic || !c._own || c._item == null) throw new InvalidOperationException("No owned live beacon");
                c.Pick();
            }
            if ((action == "enter" || action == "exit") && c._item != null)
                ForwardInteraction(c._item, TipMsgCore.i.mainplayer.GetComponent<Unit>(), action == "enter");
            if (action == "interaction" && c._item?.unitButtons?.field_Public_List_1_ButtonProperty_0?.Count > 0)
                c._item.unitButtons.field_Public_List_1_ButtonProperty_0[0].CallWhenSucceed.Invoke();
            if (action.StartsWith("live-join:", StringComparison.Ordinal))
            {
                var match = action.Substring("live-join:".Length);
                if (!c._remotes.TryGetValue(match, out var remote)) throw new InvalidOperationException("Remote beacon not found: " + match);
                var buttons = remote._item?.unitButtons?.field_Public_List_1_ButtonProperty_0;
                if (buttons == null || buttons.Count == 0 || buttons[0].ButtonName != "加入" + remote.GameTitle) throw new InvalidOperationException("Remote native join button missing");
                buttons[0].CallWhenSucceed.Invoke();
            }
            if (action.StartsWith("live-press-join:", StringComparison.Ordinal))
            {
                var match = action.Substring("live-press-join:".Length);
                if (!c._remotes.TryGetValue(match, out var remote) || remote._item == null)
                    throw new InvalidOperationException("Remote beacon not found: " + match);
                var unit = TipMsgCore.i.mainplayer.GetComponent<Unit>();
                if (Vector3.Distance(unit.transform.position, remote._item.transform.position) > 6)
                    throw new InvalidOperationException("Player is not near the remote beacon");
                ForwardInteraction(remote._item, unit, true);
                var grid = UIMainSystem.Instance.ViewAPI.transform.Find("Canvas/Rect/动作列表/StateRoot/Grid");
                var label = "加入" + remote.GameTitle;
                var text = grid.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(false)
                    .First(t => t.text == label && t.transform.parent.parent.Pointer == grid.Pointer);
                var button = text.transform.parent.Find("按钮").GetComponent<UGUI_ButtonEvent>();
                var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
                button.OnPointerDown(pointer); button.OnPointerUp(pointer); button.OnPointerClick(pointer);
            }
            if (action.StartsWith("live-host-", StringComparison.Ordinal))
            {
                if (c._diagnostic || !c._own || c._item?.stat != CarryStat.HasPutDown)
                    throw new InvalidOperationException("No placed owned live beacon");
                var unit = TipMsgCore.i.mainplayer.GetComponent<Unit>();
                if (Vector3.Distance(unit.transform.position, c._item.transform.position) > 6)
                    throw new InvalidOperationException("Player is not near the owned beacon");
                ForwardInteraction(c._item, unit, true);
                if (action != "live-host-menu")
                {
                    string label = action == "live-host-pick" ? "搬起" : action == "live-host-view" ? "查看" : action == "live-host-start" ? "全员集合" : "";
                    var data = c._item.unitButtons.buttonsData?.Buttons;
                    if (label.Length == 0 || data?.Count != 3) throw new InvalidOperationException("Native host interaction rows missing");
                    int index = -1;
                    for (int i = 0; i < data.Count; i++) if (data[i].ButtonText == label) index = i;
                    if (index < 0) throw new InvalidOperationException("Native host interaction text missing");
                    var actionRoot = UIMainSystem.Instance.ViewAPI.transform.Find("Canvas/Rect/动作列表/StateRoot/Grid");
                    var text = actionRoot.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(false).First(t => t.text == label && t.transform.parent.parent.Pointer == actionRoot.Pointer);
                    var button = text.transform.parent.Find("按钮").GetComponent<UGUI_ButtonEvent>();
                    var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
                    button.OnPointerDown(pointer); button.OnPointerUp(pointer); button.OnPointerClick(pointer);
                }
            }
            if (action == "clear") { c.Clear(); c._diagnostic = false; }
            if (action == "buttons" && c._item?.unitButtons != null)
            {
                c._item.unitButtons._interactionUnit_k__BackingField = TipMsgCore.i.mainplayer.GetComponent<Unit>();
                c._item.unitButtons.OpenButtons();
            }
            report["carryUI"] = new JObject { ["visible"] = c._carryUI.Visible, ["error"] = c._carryUI.LastError, ["jumpPressed"] = c._carryUI.JumpPressed };
            report["installed"] = true;
            report["exists"] = c._item != null;
            report["nativeRecycleCalls"] = _nativeRecycleCalls;
            report["remoteCount"] = c._remotes.Count;
            report["remotes"] = new JArray(c._remotes.Select(pair => new JObject {
                ["matchId"] = pair.Key, ["exists"] = pair.Value._item != null,
                ["pointer"] = pair.Value._item?.Pointer.ToString() }));
            if (c._item != null)
            {
                report["stat"] = c._item.stat.ToString(); report["picker"] = c._item.picker != null;
                report["ownsNativeBeacon"] = OnlineTeamSystem.Instance.ownBeacon?.Pointer == c._item.Pointer;
                report["nativeHasBeacon"] = IOnlineTeamSystem.HasBeacon;
                report["nativeRegistered"] = OnlineTeamSystem.Instance.beacons.TryGetValue(c._nativeOwner, out var registered) && registered?.Pointer == c._item.Pointer;
                report["playerId"] = c._nativeOwner;
                report["position"] = c._item.transform.position.ToString();
                report["targetPosition"] = new JObject { ["x"] = c._item.targetPos.x, ["y"] = c._item.targetPos.y, ["z"] = c._item.targetPos.z };
                report["unrestrictedPlacement"] = true;
                report["nativeIsPickUp"] = IOnlineTeamSystem.IsPickUp;
                report["nativeIsPutDown"] = IOnlineTeamSystem.IsPutDown;
                report["placing"] = c._placing;
                report["buttons"] = c._item.unitButtons?.field_Public_List_1_ButtonProperty_0?.Count;
                var rows = c._item.unitButtons?.buttonsData?.Buttons;
                report["interactionRows"] = InteractionRows(rows);
                var actionGrid = SingletonMonoUI<UIMainSystem>._Instance?.ViewAPI?.transform.Find("Canvas/Rect/动作列表/StateRoot/Grid");
                report["visibleRows"] = actionGrid == null ? null : new JArray(actionGrid.GetComponentsInChildren<Il2CppTMPro.TMP_Text>(false)
                    .Where(t => t.gameObject.name == "文字" && t.transform.parent.parent.Pointer == actionGrid.Pointer)
                    .OrderByDescending(t => t.transform.position.y)
                    .Select(t => new JObject { ["text"] = t.text, ["main"] = t.transform.parent.Find("高亮")?.gameObject.activeInHierarchy ?? false }));
                report["firstButton"] = c._item.unitButtons?.field_Public_List_1_ButtonProperty_0?[0]?.ButtonName;
                report["buttonType"] = (int?)c._item.unitButtons?.field_Public_List_1_ButtonProperty_0?[0]?.ButtonType;
                report["interactionUnit"] = c._item.unitButtons?.interactionUnit != null;
                report["componentEnabled"] = c._item.unitButtons?.enabled;
                // Read existing instances only: status must not initialize native systems.
                try
                {
                    var grids = Singleton<PlacementGridSystem>._Instance;
                    var grid = grids?.currentGrid;
                    report["placement"] = new JObject
                    {
                        ["initialized"] = grids != null,
                        ["configReady"] = grids?.cfg != null,
                        ["gridPath"] = grids?.gridPath,
                        ["gridCount"] = grids?.grids?.Count,
                        ["rootActive"] = grids?.rootTransform?.gameObject.activeInHierarchy,
                        ["gridActive"] = grids?.gridTransform?.gameObject.activeInHierarchy,
                        ["currentGrid"] = grid != null,
                        ["entryActive"] = grid?.entry?.gameObject.activeInHierarchy,
                        ["rendererEnabled"] = grid?.entry?.meshRenderer?.enabled,
                        ["beaconColliderReady"] = c._item.gridCollider != null,
                        ["carryItemReady"] = c._item.carryItem != null,
                        ["carryState"] = c._item.carryItem?._CarryState.ToString()
                    };
                }
                catch (Exception e) { report["placementError"] = e.ToString(); }
                try
                {
                    var ui = SingletonMonoActived<UIMgr>._Instance;
                    var data = UIDataTable.Get<ePanelID>(ePanelID.UI_Root_OnlineTeamBeacon);
                    report["beaconHudConfig"] = data == null ? null : new JObject { ["name"] = data.name, ["path"] = data.assetPath, ["cache"] = data.cacheCount };
                    var panel = ui?.GetPanelFromActive((int)ePanelID.UI_Root_OnlineTeamBeacon);
                    report["beaconHud"] = new JObject
                    {
                        ["managerReady"] = ui != null,
                        ["registered"] = panel != null,
                        ["ready"] = panel?.isReady,
                        ["visible"] = panel?.customVisibleFlag,
                        ["state"] = panel?.m_PanelState.ToString(),
                        ["viewReady"] = panel?.abstractPanel != null,
                        ["openRequests"] = panel?.m_OpenInfoList?.Count,
                        ["type"] = panel?.abstractPanel?.GetIl2CppType()?.FullName,
                        ["nodes"] = panel?.abstractPanel == null ? null : new JArray(panel.abstractPanel.GetComponentsInChildren<Transform>(true).Select(t => new JObject { ["name"] = t.gameObject.name, ["active"] = t.gameObject.activeInHierarchy, ["button"] = t.GetComponent<UnityEngine.UI.Button>() != null }))
                    };
                }
                catch (Exception e) { report["beaconHudError"] = e.ToString(); }
            }
        }
        catch (Exception e) { report["error"] = e.ToString(); }
        System.IO.File.WriteAllText(path, report.ToString());
    }
    static JArray? InteractionRows(Il2CppSystem.Collections.Generic.List<UIMainDefine.InteractionButtonsData.ButtonProperty>? rows)
    {
        if (rows == null) return null;
        var result = new JArray();
        for (int i = 0; i < rows.Count; i++)
        {
            var b = rows[i];
            result.Add(new JObject { ["text"] = b.ButtonText, ["main"] = b.isMainButton, ["type"] = (int)b.ButtonType });
        }
        return result;
    }
    long _nativeOwner;
    float _retry;
    JObject? _pending;
    public NativeArcadeBeacon(Action<JObject> publish, Action<string> join, Action open, Action<string> notice, Action leave, Action<string> view, Action<string> start, bool child = false)
    {
        _child = child;
        _publish = publish; _join = join; _open = open; _notice = notice; _leave = leave; _view = view; _start = start;
        if (child) return;
        if (_current != null) throw new InvalidOperationException("Arcade beacon already installed");
        _current = this;
        try
        {
            Patch(typeof(OnlineTeamBeacon), "UpdateButtons", nameof(ButtonsPrefix));
            Patch(typeof(OnlineTeamBeacon), "OnPreOpenButtons", nameof(ButtonsPrefix));
            Patch(typeof(OnlineTeamBeacon), "OnUnitEnter", nameof(EnterPrefix));
            Patch(typeof(OnlineTeamBeacon), "OnUnitExit", nameof(ExitPrefix));
            _patches.Patch(AccessTools.DeclaredMethod(typeof(UnitInteractionButton), "OpenButtons") ?? throw new MissingMethodException("UnitInteractionButton.OpenButtons"),
                postfix: new HarmonyMethod(typeof(NativeArcadeBeacon), nameof(InteractionTextPostfix)));
            Patch(typeof(OnlineTeamBeacon), "PickUp", nameof(PickPrefix));
            Patch(typeof(OnlineTeamBeacon), "PutDown", nameof(PutPrefix));
            Patch(typeof(OnlineTeamBeacon), "TakeBack", nameof(BackPrefix));
            Patch(typeof(OnlineTeamBeacon), "Recycle", nameof(RecyclePrefix));
            Patch(typeof(OnlineTeamSystem), "PutDown", nameof(SystemPutPrefix), Type.EmptyTypes);
            Patch(typeof(OnlineTeamSystem), "TakeBack", nameof(SystemBackPrefix), Type.EmptyTypes);
        }
        catch { Dispose(); throw; }
    }
    void Patch(Type type, string method, string prefix, Type[]? args = null) =>
        _patches.Patch(AccessTools.DeclaredMethod(type, method, args) ?? throw new MissingMethodException(type.Name, method),
            prefix: new HarmonyMethod(typeof(NativeArcadeBeacon), prefix));
    static NativeArcadeBeacon? Find(OnlineTeamBeacon item)
    {
        var root = _current;
        if (root?._item?.Pointer == item.Pointer) return root;
        return root?._remotes.Values.FirstOrDefault(c => c._item?.Pointer == item.Pointer);
    }
    static bool IsMine(OnlineTeamBeacon item) => Find(item) != null;
    static bool ButtonsPrefix(OnlineTeamBeacon __instance)
    {
        var c = Find(__instance);
        if (c == null) return true;
        // Initialize can call back before unitButtons is ready. Never install native MP delegates.
        if (!c._initializing && !c._removing && !c._disposed)
            try { c.SetButtons(); } catch (Exception e) { c._notice(e.Message); }
        return false;
    }
    // Desktop UnitInteractionButton omits ButtonText when converting its entries.
    // Fill the native UI data after conversion, preserving the native callbacks,
    // keyboard shortcuts, priority stack and exit cleanup.
    static void InteractionTextPostfix(UnitInteractionButton __instance)
    {
        var root = _current;
        var c = root?._item?.unitButtons?.Pointer == __instance.Pointer ? root :
            root?._remotes.Values.FirstOrDefault(r => r._item?.unitButtons?.Pointer == __instance.Pointer);
        if (c == null || c._disposed || c._removing) return;
        try
        {
            var source = __instance.field_Public_List_1_ButtonProperty_0;
            var target = __instance.buttonsData?.Buttons;
            if (source == null || target == null || source.Count != target.Count) return;
            for (int i = 0; i < source.Count; i++) target[i].ButtonText = source[i].ButtonName;
            UIMainSystem.Instance.ShowInteractionButtons();
        }
        catch (Exception ex) { c._notice(ex.Message); }
    }
    static bool EnterPrefix(OnlineTeamBeacon __instance, Unit unit) => ForwardInteraction(__instance, unit, true);
    static bool ExitPrefix(OnlineTeamBeacon __instance, Unit unit) => ForwardInteraction(__instance, unit, false);
    static bool ForwardInteraction(OnlineTeamBeacon item, Unit unit, bool enter)
    {
        if (!IsMine(item)) return true;
        // Beacon callbacks include native team semantics; use only the underlying interaction UI.
        var c = Find(item)!;
        var player = TipMsgCore.i?.mainplayer;
        if (c._disposed || c._removing || c._initializing || c._forwardingInteraction || player == null || unit == null ||
            player.GetComponent<Unit>()?.Pointer != unit.Pointer || item.unitButtons == null) return false;
        c._forwardingInteraction = true;
        try
        {
            if (enter)
            {
                c.SetButtons(); item.unitButtons.enabled = true;
                // Multiple native collider notifications must not repeatedly open the panel.
                if (item.unitButtons.interactionUnit?.Pointer != unit.Pointer)
                {
                    item.unitButtons._interactionUnit_k__BackingField = unit;
                    item.unitButtons.OpenButtons();
                }
            }
            else
            {
                // There is no CloseButtons API; OnExit performs native panel cleanup.
                var collider = unit.GetComponent<Collider>() ?? unit.GetComponentInChildren<Collider>();
                if (collider != null) item.unitButtons.OnExit(collider);
                item.unitButtons._interactionUnit_k__BackingField = null;
            }
        }
        catch (Exception e) { c._notice(e.Message); }
        finally { c._forwardingInteraction = false; }
        return false;
    }
    static void PickPrefix(OnlineTeamBeacon __instance, ref bool netReq) { if (IsMine(__instance)) netReq = false; }
    static void PutPrefix(OnlineTeamBeacon __instance, ref bool netReq)
    {
        if (!IsMine(__instance)) return;
        netReq = false;
        // Native placement also reaches this method from its own HUD button.
        // Track that path as well as the custom interaction button.
        var c = Find(__instance)!;
        if (c._own) c._placing = true;
    }
    static void BackPrefix(OnlineTeamBeacon __instance, ref bool netReq) { if (IsMine(__instance)) netReq = false; }
    static void RecyclePrefix(OnlineTeamBeacon __instance)
    {
        if (Find(__instance) is not { } c) return;
        _nativeRecycleCalls++;
        Debug.Log($"[Arcade] Native beacon recycle: match={c._match}, removing={c._removing}, count={_nativeRecycleCalls}");
    }
    static bool SystemPutPrefix(ref bool __result)
    {
        if (_current?._own != true || _current._item == null) return true;
        // Only our owned Mod beacon bypasses native ground/grid restrictions.
        if (OnlineTeamSystem.Instance.ownBeacon?.Pointer != _current._item.Pointer) return true;
        __result = _current.Put();
        return false;
    }
    static bool SystemBackPrefix()
    {
        if (_current?._own != true || _current._item == null) return true;
        if (_current._diagnostic) { _current.Clear(); _current._diagnostic = false; }
        else _current._leave();
        return false;
    }
    public void Apply(JObject state, string self)
    {
        if (_disposed || _removing) return;
        if (_diagnostic && (string?)state["matchId"] != "local-probe") return;
        _state = state; _self = self;
        string match = (string?)state["matchId"] ?? "", host = (string?)state["hostId"] ?? "";
        if ((bool?)state["exists"] != true || (string?)state["phase"] != "lobby") { ClearLocal(); return; }
        if (_match != match || _host != host) { ClearLocal(); _match = match; _host = host; }
        _own = host == self;
        // A directory beacon must be retired before Get/Initialize installs the selected one.
        // Keep it discoverable by the native guards throughout its teardown.
        if (!_child && _remotes.TryGetValue(match, out var previous))
        {
            previous.Dispose();
            _remotes.Remove(match);
        }
        var metadata = state["beacon"] as JObject;
        // Existing local movement wins over delayed snapshots. A freshly loaded/new host must
        // first restore the published placement instead of silently picking the beacon up.
        if (_own && _item != null)
        {
            _item.SetInfo(DisplayTitle, 0, (state["players"] as JArray)?.Count ?? (int?)state["playerCount"] ?? 1, Capacity);
            _item.UpdateTitle();
            return;
        }
        if (metadata == null || (bool?)metadata["placed"] != true)
        { if (_own) CreateHeld(); else RemoveItem(); return; }
        if ((string?)metadata["scene"] != SceneManager.GetActiveScene().name)
        { RemoveItem(); return; }
        if (_own && OnlineTeamSystem.Instance.ownBeacon != null)
        { _notice("请先收回原版游戏信标，再恢复" + GameTitle + "信标。"); return; }
        var pos = new Vector3((float)metadata["x"]!, (float)metadata["y"]!, (float)metadata["z"]!);
        float yaw = (float)metadata["yaw"]!;
        if (_item == null)
        {
            _scene = SceneManager.GetActiveScene().name;
            _nativeOwner = _own ? PlayerSystem.Instance.MainPlayerID : (long)metadata["ownerId"]!;
            _item = OnlineTeamBeacon.Get(OnlineTeamGameType.Casual);
            InitializeItem(pos, yaw);
            SetButtons();
        }
        _item.transform.SetPositionAndRotation(pos, Quaternion.Euler(0, yaw, 0));
        _item.SetInfo(DisplayTitle, 0, (state["players"] as JArray)?.Count ?? (int?)state["playerCount"] ?? 1, Capacity);
        _item.UpdateTitle();
        if (_own)
        {
            OnlineTeamSystem.Instance.beacons[_nativeOwner] = _item;
            OnlineTeamSystem.Instance._ownBeacon_k__BackingField = _item;
            if ((long?)metadata["ownerId"] != _nativeOwner) Queue(true);
        }
    }
    void InitializeItem(Vector3 position, float yaw)
    {
        _initializing = true;
        try { _item!.Initialize(_nativeOwner, position, yaw, CarryStat.HasPutDown); }
        finally { _initializing = false; }
        // Native Casual beacon icon (UIReader.GetTeamGamePlayIcon(ModeItems, 1)).
        _item!.UpdateIcon("Texture/Icon/Flag/icon_xiaoditurenwufenlei_tiaozhani_04");
        SetButtons();
    }
    void CreateHeld()
    {
        var player = TipMsgCore.i?.mainplayer;
        if (player == null) return;
        if (OnlineTeamSystem.Instance.ownBeacon != null) { _notice("请先收回原版游戏信标，再创建" + GameTitle + "信标。"); return; }
        _scene = SceneManager.GetActiveScene().name;
        _nativeOwner = PlayerSystem.Instance.MainPlayerID;
        _item = OnlineTeamBeacon.Get(OnlineTeamGameType.Casual);
        InitializeItem(player.transform.position, player.transform.eulerAngles.y);
        _item.SetInfo(DisplayTitle, 1, 1, Capacity);
        Pick();
    }
    string GameTitle => (string?)_state?["gameType"] == "doudizhu" ? "斗地主" : "消失方块";
    int Capacity => (string?)_state?["gameType"] == "doudizhu" ? 3 : 16;
    string DisplayTitle => ((string?)_state?["hostName"] ?? (_own ? TipMsgCore.i?.mainplayername : null) ?? "房主").Replace("<", "＜").Replace(">", "＞") + "的" + GameTitle;
    void RecycleOwn() { if (_diagnostic) { Clear(); _diagnostic = false; } else _leave(); }
    void BeginGrid()
    {
        if (_showingGrid) return;
        _showingGrid = true;
        var grids = Singleton<PlacementGridSystem>._Instance?.grids;
        if (grids != null) foreach (var pair in grids) { var entry = pair.Value.entry; if (entry != null) _gridVisibility[pair.Key] = (entry, entry.gameObject.activeSelf, entry.meshRenderer?.enabled ?? false); }
        IPlacementGridSystem.SetActiveGrids(true);
    }
    void EndCarry()
    {
        _carryUI.Hide();
        if (!_showingGrid) return;
        _showingGrid = false;
        IPlacementGridSystem.currentGrid?.HidePlaceTips();
        IPlacementGridSystem.SetActiveGrids(false);
        foreach (var saved in _gridVisibility.Values) if (saved.entry != null) { saved.entry.gameObject.SetActive(saved.active); if (saved.entry.meshRenderer != null) saved.entry.meshRenderer.enabled = saved.renderer; }
        _gridVisibility.Clear();
    }
    void Pick()
    {
        if (!_own || _item == null || TipMsgCore.i?.mainplayer == null) return;
        // PickUp dispatches native carry/UI events synchronously. Those handlers
        // query IOnlineTeamSystem.HasBeacon/IsPickUp, so ownership must already
        // be visible when the event is dispatched.
        var native = OnlineTeamSystem.Instance;
        native.beacons[_nativeOwner] = _item;
        native._ownBeacon_k__BackingField = _item;
        BeginGrid();
        _item.PickUp(TipMsgCore.i.mainplayer.GetComponent<Unit>(), false);
        _item.UpdateTitle();
        if (!_diagnostic) _open(); // Hide the room while carrying.
        Queue(false);
        SetButtons();
    }
    void PreviewPlacement()
    {
        if (_item == null) return;
        OnlineTeamSystem.Instance.OnUpdate();
        int grid = IPlacementGridSystem.DetectGrid(_item.transform.position + Vector3.up * 5, out _);
        IPlacementGridSystem.SetCurrentGrid(grid);
        // The grid is visual guidance only. A Mod beacon can also be placed off-grid.
        IPlacementGridSystem.currentGrid?.SetPlaceTips(_item.gridCollider, _item.carryItem, true);
    }
    bool Put()
    {
        var player = TipMsgCore.i?.mainplayer;
        if (!_own || _item == null || player == null || _placing) return false;
        if (_item.stat != CarryStat.HasPickedUp) return false;
        // The carry root is the visible placement preview. Do not require a grid,
        // ground hit, CanPlace result, or the native manager's placement permission.
        // targetPos still refers to the previous placement while being carried.
        try
        {
            _item.PutDown(_item.transform.position, _item.transform.eulerAngles.y, false);
            return true;
        }
        catch { _placing = false; throw; }
    }
    void SetButtons()
    {
        if (_disposed || _removing || _settingButtons || _item?.unitButtons == null) return;
        bool placedOwner = _own && _item.stat == CarryStat.HasPutDown;
        var existing = _item.unitButtons.field_Public_List_1_ButtonProperty_0;
        string[] labels = placedOwner ? new[] { "全员集合", "查看", "搬起" } : new[] { _own ? "放下信标" : "加入" + GameTitle };
        if (_callbacks.Count > 0 && existing != null && existing.Count == labels.Length &&
            labels.Select((label, i) => existing[i].ButtonName == label && !existing[i].isMainButton).All(ok => ok)) return;
        _settingButtons = true;
        try
        {
        var buttons = _item.unitButtons;
        // Replace native delegates, retaining only their icon category.
        var old = buttons.field_Public_List_1_ButtonProperty_0;
        var type = old != null && old.Count > 0 ? old[0].ButtonType : default;
        var list = new Il2CppSystem.Collections.Generic.List<UnitInteractionButton.ButtonProperty>();
        var roots = new List<UnityAction>();
        var item = _item;
        string match = _match, host = _host;
        var stat = item.stat;
        bool own = _own;
        void Add(string name, Action action)
        {
            UnityAction callback = (UnityAction)(() =>
            {
                if (_disposed || _removing || _item == null || _item.Pointer != item.Pointer || _match != match || _host != host || _own != own || _item.stat != stat) return;
                try { action(); } catch (Exception ex) { _notice(ex.Message); }
            });
            roots.Add(callback);
            var ev = new UnityEvent(); ev.AddListener(callback);
            list.Add(new UnitInteractionButton.ButtonProperty { isMainButton = false, ButtonName = name, ButtonType = type,
                TriggerType = UnitInteractionButton.eTriggerType.Click, CallWhenSucceed = ev });
        }
        if (placedOwner)
        {
            // The native desktop list draws entries in reverse order.
            Add("全员集合", () => _start(match));
            Add("查看", () => _view(match));
            Add("搬起", Pick);
        }
        else if (_own) Add("放下信标", () => Put());
        else Add("加入" + GameTitle, () => { if (_diagnostic) _notice("本地检查：加入交互已触发"); else _join(_match); });
        buttons.field_Public_List_1_ButtonProperty_0 = list;
        _callbacks.AddRange(roots); // Retain delegates referenced by an already-open interaction panel.
        buttons.UpdateButtons();
        buttons.enabled = true;
        }
        finally { _settingButtons = false; }
    }
    void Queue(bool placed)
    {
        if (_item == null || _publishingDisabled) return;
        // PutDown updates its target before the carry animation finishes.
        var p = placed ? _item.targetPos : _item.transform.position;
        _pending = new JObject { ["scene"] = _scene, ["ownerId"] = _nativeOwner, ["placed"] = placed,
            ["x"] = p.x, ["y"] = p.y, ["z"] = p.z, ["yaw"] = placed ? _item.targetRotY : _item.transform.eulerAngles.y };
        _retry = 0;
    }
    public void DisablePublishing()
    {
        _pending = null;
        if (_publishingDisabled) return;
        _publishingDisabled = true;
        _notice("当前Mod服务器不支持信标同步，请升级服务器；本局已停止重试。");
    }
    public void Acknowledge(JObject? metadata)
    { if (_pending != null && JToken.DeepEquals(_pending, metadata)) _pending = null; }
    public void Tick()
    {
        foreach (var remote in _remotes.Values) remote.Tick();
        if (_item == null) { EndCarry(); return; }
        if (SceneManager.GetActiveScene().name != _scene) { Clear(); return; }
        // Custom rooms do not join native MP. Drive its local placement preview
        // while carrying so the grid and PutDown use the same native target.
        if (_own && _item.stat == CarryStat.HasPickedUp)
        {
            PreviewPlacement();
            _carryUI.Show(() => Put(), RecycleOwn);
        }
        else EndCarry();
        if (_placing && _item.stat == CarryStat.HasPutDown)
        { _placing = false; Queue(true); SetButtons(); }
        if (!_diagnostic && !_publishingDisabled && _pending != null && Time.unscaledTime >= _retry)
        { _retry = Time.unscaledTime + 3; _publish((JObject)_pending.DeepClone()); }
    }
    void RemoveItem()
    {
        if (_removing) return;
        _removing = true;
        try
        {
        EndCarry();
        if (_item == null) return;
        var item = _item;
        // Close interaction before recycling: an open panel can retain callbacks and input focus.
        var buttons = item.unitButtons;
        if (buttons != null)
        {
            try
            {
                if (buttons.buttonsData != null)
                    UIMainManager.CloseInteractionButtons(buttons.buttonsData.KeyID);
            }
            catch (Exception e) { _notice(e.Message); }
            var unit = buttons.interactionUnit ?? TipMsgCore.i?.mainplayer?.GetComponent<Unit>();
            var collider = unit?.GetComponent<Collider>() ?? unit?.GetComponentInChildren<Collider>();
            try { if (collider != null) buttons.OnExit(collider); }
            catch (Exception e) { _notice(e.Message); }
            finally { buttons._interactionUnit_k__BackingField = null; buttons.enabled = false; }
        }
        var native = OnlineTeamSystem.Instance;
        if (native.beacons.TryGetValue(_nativeOwner, out var registered) && registered?.Pointer == item.Pointer)
            native.beacons.Remove(_nativeOwner);
        if (native.ownBeacon?.Pointer == item.Pointer)
            native._ownBeacon_k__BackingField = null;
        // Native TakeBack(false) already calls Recycle. A second Recycle returns
        // the same object to its pool twice and may corrupt a subsequently rented beacon.
        item.TakeBack(false); _item = null; _callbacks.Clear();
        }
        finally { _removing = false; }
    }
    public void ApplyRooms(JArray rooms, string self)
    {
        if (_child) return;
        var keep = new HashSet<string>();
        foreach (var room in rooms.OfType<JObject>())
        {
            string id = (string?)room["matchId"] ?? "";
            if (id.Length == 0 || id == _match || (string?)room["hostId"] == self ||
                (string?)room["phase"] != "lobby" || room["beacon"] is not JObject metadata || (bool?)metadata["placed"] != true) continue;
            keep.Add(id);
            if (!_remotes.TryGetValue(id, out var remote))
                _remotes[id] = remote = new NativeArcadeBeacon(_publish, _join, _open, _notice, _leave, _view, _start, true);
            var state = (JObject)room.DeepClone(); state["exists"] = true;
            remote.Apply(state, self);
        }
        foreach (var id in _remotes.Keys.Where(id => !keep.Contains(id)).ToArray())
        { _remotes[id].Dispose(); _remotes.Remove(id); }
    }
    public void Clear()
    {
        foreach (var remote in _remotes.Values) remote.Dispose();
        _remotes.Clear(); ClearLocal();
    }
    void ClearLocal() { RemoveItem(); _pending = null; _match = ""; _host = ""; _own = false; _placing = false;  _publishingDisabled = false; }
    public void Dispose()
    { if (_disposed) return; _disposed = true; try { Clear(); } finally { _carryUI.Dispose(); if (!_child) _patches.UnpatchSelf(); if (_current == this) _current = null; } }
}
