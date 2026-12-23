using System;
using System.Collections.Generic;
using System.Reflection;
using System.Linq;
using Newtonsoft.Json.Linq;
using HarmonyLib;
using Il2Cpp;
using Il2CppInutan;
using UnityEngine;

namespace ArcadeModule;

/// <summary>Native game-hall entry and room controls. No native room is created for the custom game.</summary>
internal sealed class NativeArcadeUI : IDisposable
{
    private const string HarmonyId = "arcade.module.native-ui";
    private const string BlocksGameType = "blocks";
    private const string DoudizhuGameType = "doudizhu";
    private const int BlocksMaxPlayers = 16; // Chat.Protocol.ArcadeProtocol.MaxPlayers.
    private const int DoudizhuMaxPlayers = 3;
    private static NativeArcadeUI? _current;
    private readonly Action _open, _create, _join, _start;
    private readonly List<Callback<Il2CppSystem.Object>> _callbacks = new();
    private HarmonyLib.Harmony? _harmony;
    private bool _custom, _disposed, _writingCard, _membersOnly;
    private UIResLoader? _avatarLoader;
    private readonly Dictionary<int, Sprite?> _avatars = new();

    internal static int LocalHeadId => Math.Max(0, IPlayerSystem.MainPlayerModel?.Head ?? 0);
    private Sprite? PlayerAvatar(JObject player)
    {
        int head = (string?)player["id"] == _selfId ? LocalHeadId : (int?)player["headId"] ?? 0;
        if (head <= 0) return null;
        if (_avatars.TryGetValue(head, out var cached)) return cached;
        Sprite? sprite = null;
        try
        {
            string resource = UIReader.GetHeadIcon(head);
            if (!string.IsNullOrEmpty(resource)) sprite = (_avatarLoader ??= UIResLoader.Allocate()).GetSprite(resource);
        }
        catch (Exception ex) { Debug.LogWarning($"[Arcade] Avatar {head}: {ex.Message}"); }
        _avatars[head] = sprite;
        return sprite;
    }
    private int _originalCount;
    private int _lastCardClickFrame = -1;
    private bool _openingCard;
    private Callback<Il2CppSystem.Object>? _cardCallback;
    private Callback<Il2CppSystem.Object>? _ddzCardCallback;
    private IntPtr _roomOwner, _renderedView;
    private UI_TeamGamePlay_ViewCtrl? _list;
    private Texture2D? _cardTexture;
    private Sprite? _cardSprite;
    private Texture2D? _doudizhuCardTexture;
    private Sprite? _doudizhuCardSprite;

    /// <summary>The custom game currently selected in the native hall.</summary>
    public string SelectedGameType { get; private set; } = BlocksGameType;
    /// <summary>Raised before the selected custom room is opened.</summary>
    public Action<string>? GameSelected { get; set; }

    private bool IsDoudizhu => SelectedGameType == DoudizhuGameType;
    private int CurrentMaxPlayers => IsDoudizhu ? DoudizhuMaxPlayers : BlocksMaxPlayers;
    private string CurrentGameTitle => IsDoudizhu ? "斗地主" : "消失方块";

    private void SelectGame(string gameType)
    {
        SelectedGameType = gameType == DoudizhuGameType ? DoudizhuGameType : BlocksGameType;
        try { GameSelected?.Invoke(SelectedGameType); }
        catch (Exception ex) { Debug.LogError("[Arcade] Game selection callback: " + ex); }
    }

    private Sprite CardSprite()
    {
        if (_cardSprite != null) return _cardSprite;
        // Native poster textures include transparent margins inside their 512x700
        // image rect. Preserve that padding: an opaque full-rect poster overlaps
        // its neighbours even when the card transforms have identical geometry.
        const int width = 256, height = 350;
        _cardTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var pixels = new Color32[width * height];
        for (int y = 24; y < 339; y++)
        for (int x = 39; x < 217; x++)
        {
            Color color = Color.white;
            if (x >= 42 && x < 214 && y >= 27 && y < 336)
            {
                color = Color.Lerp(new Color(.08f,.12f,.28f), new Color(.24f,.12f,.48f), y / (float)height);
                int row = (y - 100) / 30, col = (x - 51) / 31;
                if (y >= 100 && y < 280 && x >= 51 && x < 206 && (y - 100) % 30 < 23 && (x - 51) % 31 < 24 && (row + col) % 5 != 0)
                    color = (row + col) % 4 == 0 ? new Color(1f,.27f,.36f) : new Color(.18f,.75f,.94f);
                if (y >= 307) color = new Color(.85f,.04f,.11f);
                if (y < 80) color = new Color(.98f,.69f,.02f);
            }
            pixels[y * width + x] = color;
        }
        _cardTexture.SetPixels32(pixels);
        _cardTexture.Apply();
        _cardSprite = Sprite.Create(_cardTexture, new Rect(0,0,width,height), new Vector2(.5f,.5f));
        return _cardSprite;
    }

    private Sprite DoudizhuCardSprite()
    {
        if (_doudizhuCardSprite != null) return _doudizhuCardSprite;
        const int width = 256, height = 350;
        _doudizhuCardTexture = new Texture2D(width, height, TextureFormat.RGBA32, false);
        var pixels = new Color32[width * height];
        for (int y = 24; y < 339; y++)
        for (int x = 39; x < 217; x++)
        {
            Color color = Color.white;
            if (x >= 42 && x < 214 && y >= 27 && y < 336)
            {
                color = new Color(.10f, .27f, .16f);
                if (x < 53 || x >= 203 || y < 38 || y >= 325) color = new Color(.86f, .62f, .12f);
                // Three overlapping playing cards, with a diamond, spade and
                // heart on a green felt / gold frame poster.
                for (int card = 0; card < 3; card++)
                {
                    float angle = (1 - card) * .22f;
                    float dx = x - (88 + card * 40), dy = y - (card == 1 ? 212 : 195);
                    float u = dx * Mathf.Cos(angle) + dy * Mathf.Sin(angle);
                    float v = -dx * Mathf.Sin(angle) + dy * Mathf.Cos(angle);
                    if (Mathf.Abs(u) >= 28 || Mathf.Abs(v) >= 52) continue;
                    color = Mathf.Abs(u) >= 25 || Mathf.Abs(v) >= 49 ? new Color(.84f, .67f, .30f) : new Color(1f, .97f, .87f);
                    float a = u / 16f, b = v / 18f;
                    bool symbol = card == 0 ? Mathf.Abs(a) + Mathf.Abs(b) < 1f :
                        card == 1 ? Mathf.Abs(a) + Mathf.Abs(b - .15f) < 1f || (Mathf.Abs(a) < .18f && b > -.95f && b < -.3f) :
                        (a + .45f) * (a + .45f) + (b - .3f) * (b - .3f) < .32f ||
                        (a - .45f) * (a - .45f) + (b - .3f) * (b - .3f) < .32f || (b < .3f && b > -1f && Mathf.Abs(a) < (b + 1f) * .75f);
                    if (symbol) color = card == 1 ? new Color(.07f, .10f, .13f) : new Color(.82f, .08f, .12f);
                }
                if (y >= 78 && y < 112 && x >= 83 && x < 173 &&
                    (y < 90 || x < 95 || x >= 161 || Mathf.Abs(x - 128) < (y - 83) * .55f))
                    color = new Color(.98f, .82f, .20f);
                if (y >= 286 && y < 317) color = new Color(.98f, .82f, .20f);
                // Match the native header/footer areas used by its white labels.
                if (y >= 307) color = new Color(.85f, .04f, .11f);
                if (y < 80) color = new Color(.98f, .69f, .02f);
            }
            pixels[y * width + x] = color;
        }
        _doudizhuCardTexture.SetPixels32(pixels);
        _doudizhuCardTexture.Apply();
        _doudizhuCardSprite = Sprite.Create(_doudizhuCardTexture, new Rect(0, 0, width, height), new Vector2(.5f, .5f));
        return _doudizhuCardSprite;
    }
    private JObject? _state;
    private string _selfId = "";
    private string _status = "";

    /// <summary>A nonempty transport/server status disables room operations; closing stays available.</summary>
    public void SetStatus(string message)
    {
        if (_disposed || _status == (message ?? "")) return;
        _status = message ?? "";
        RefreshState();
    }

    private void RefreshState()
    {
        if (_disposed) return;
        var system = _custom ? SingletonMonoUI<UITeamGamePlaySystem>._Instance : null;
        if (system == null || !Owns(system) || system._ViewAPI == null) return;
        try { RenderState(system._ViewAPI); }
        catch (Exception ex) { Debug.LogError("[Arcade] Room status: " + ex); }
    }

    /// <summary>Discard membership and permissions when the runtime loses its authoritative snapshot.</summary>
    public void ClearState(string status = "")
    {
        _state = null;
        _selfId = "";
        _status = status ?? "";
        RefreshState();
    }

    /// <summary>Optional module leave request; closing the panel alone does not abandon a match.</summary>
    public Action? LeaveRequested { get; set; }
    public Action<string>? RoomSelected { get; set; }
    public Action<string>? JoinRequestedMatch { get; set; }
    private JArray _rooms = new();
    private string _selectedMatch = "";
    private readonly Dictionary<string, Callback<Il2CppSystem.Object>> _roomCallbacks = new();
    public void ApplyRooms(JArray rooms, string selectedMatch, string self)
    {
        if (_disposed) return;
        _rooms = (JArray)rooms.DeepClone();
        _selectedMatch = selectedMatch ?? "";
        _selfId = self ?? "";
        RefreshState();
    }

    private void SelectRoom(string match)
    {
        if (_disposed || !_rooms.OfType<JObject>().Any(r => (string?)r["matchId"] == match && RoomGameType(r) == SelectedGameType)) return;
        _selectedMatch = match;
        RoomSelected?.Invoke(match);
        RefreshState();
    }

    private void RenderDirectory(UI_TeamGamePlay_ViewAPI view)
    {
        // The beacon's View action opens only its member panel, not the room browser behind it.
        var rooms = _membersOnly ? Array.Empty<JObject>() : _rooms.OfType<JObject>()
            .Where(r => (bool?)r["exists"] != false && !string.IsNullOrEmpty((string?)r["matchId"]))
            .Where(r => RoomGameType(r) == SelectedGameType)
            .ToArray();
        view.Set_SelectMap_MapActive(rooms.Length > 0);
        view.Set_SelectMap_ListCount(rooms.Length);
        for (int i = 0; i < rooms.Length; i++)
        {
            var room = rooms[i];
            string match = (string)room["matchId"]!;
            if (!_roomCallbacks.TryGetValue(match, out var callback))
                _roomCallbacks[match] = callback = Callback(() => SelectRoom(match));
            string title = Plain((string?)room["hostName"] ?? "玩家") + "的游戏";
            string phase = (string?)room["phase"] ?? "lobby";
            int maxPlayers = RoomMaxPlayers(room);
            string count = ((int?)room["playerCount"] ?? 0) + "/" + maxPlayers;
            string phaseText = phase == "lobby" ? "等待加入" : phase == "bidding" ? "叫地主中" : phase == "playing" ? "出牌中" :
                phase == "finished" ? "已结束" : phase == "cancelled" ? "已取消" : "进行中";
            view.Set_SelectMap_ListItem_Info(i, IsDoudizhu ? DoudizhuCardSprite() : CardSprite(), title, count + " · " + phaseText, callback, null, null);
            if (match == _selectedMatch) view.Set_SelectMap_ListItem_Select(i);
        }
    }
    public bool IsOpen => _custom && !_disposed;

    /// <summary>Hide native controls without sending a leave request (for gameplay camera control).</summary>
    public void Hide()
    {
        if (!_custom || _disposed) return;
        var system = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
        if (system != null && Owns(system)) { UITeamGamePlayManager.Close(); HideOtherRoomViews(); CloseHall(); }
        _custom = false;
        _roomOwner = IntPtr.Zero;
    }

    /// <summary>Apply a channel snapshot on Unity's main thread, including idle/disconnected snapshots.</summary>
    public void Apply(JObject state, string selfId)
    {
        if (_disposed) return;
        _state = state;
        // A beacon can join a custom game without first clicking its hall card.
        // Adopt authoritative membership without firing the selection callback,
        // which may clear the snapshot while switching the runtime's browser.
        if ((bool?)state["exists"] == true && !string.IsNullOrEmpty(selfId) &&
            (state["players"] as JArray)?.OfType<JObject>().Any(p => (string?)p["id"] == selfId) == true)
            SelectedGameType = RoomGameType(state);
        _selfId = selfId ?? "";
        var system = _custom ? SingletonMonoUI<UITeamGamePlaySystem>._Instance : null;
        if (system != null && Owns(system) && system._ViewAPI != null)
        {
            try { RenderState(system._ViewAPI); }
            catch (Exception ex) { Debug.LogError("[Arcade] Room snapshot: " + ex); }
        }
    }

    public NativeArcadeUI(Action open, Action create, Action join, Action start)
    {
        _open = open ?? throw new ArgumentNullException(nameof(open));
        _create = create ?? throw new ArgumentNullException(nameof(create));
        _join = join ?? throw new ArgumentNullException(nameof(join));
        _start = start ?? throw new ArgumentNullException(nameof(start));
    }

    public void Install()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NativeArcadeUI));
        if (_harmony != null) return;
        if (_current != null && _current != this) throw new InvalidOperationException("Native arcade UI already installed.");
        _current = this;
        _harmony = new HarmonyLib.Harmony(HarmonyId);
        try
        {
            Patch(typeof(UI_TeamGamePlay_ViewCtrl), "Set_CreateTeam_ListCount", nameof(ListCountPrefix), nameof(ListCountPostfix));
            Patch(typeof(UITeamGamePlaySystem), "SetModels", postfix: nameof(HallSetUIPostfix));
            Patch(typeof(UI_TeamGamePlay_ViewCtrl), "Set_CreateTeam_ListItem_Info", postfix: nameof(NativeCardInfoPostfix));
            Patch(typeof(UITeamGamePlaySystem), "OnReady", postfix: nameof(RoomReadyPostfix));
            Patch(typeof(UITeamGamePlayManager), "CheckChat", nameof(ChatCheckPrefix));
            Patch(typeof(UITeamGamePlaySystem), "CreateTeamBtn", nameof(CreatePrefix));
            Patch(typeof(UITeamGamePlaySystem), "TeamAddBtn", nameof(JoinPrefix));
            Patch(typeof(UITeamGamePlaySystem), "OnStartBtn", nameof(StartPrefix));
            Patch(typeof(UITeamGamePlaySystem), "OnExitBtn", nameof(LeavePrefix));
            Patch(typeof(UITeamGamePlaySystem), "OnDissolveBtn", nameof(LeavePrefix));
            Patch(typeof(UITeamGamePlaySystem), "UpdateMember", nameof(NativeMemberPrefix));
            Patch(typeof(UITeamGamePlaySystem), "ShowMember", nameof(NativeMemberPrefix));
            Patch(typeof(UITeamGamePlaySystem), "OnReturn", nameof(ReturnPrefix));
            Patch(typeof(UITeamGamePlaySystem), "Close", postfix: nameof(RoomClosedPostfix));
            Patch(typeof(UITeamGamePlaySystem), "OnSelectItem", nameof(NativeSelectionPrefix));
            // Support hot-loading while the native hall is already open.
            var room = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
            if (room != null && room.IsActive && room._ViewAPI != null) room.SetModels();
            MelonLoader.MelonEvents.OnUpdate.Subscribe(TickCards);
        }
        catch { Dispose(); throw; }
    }

    private void Patch(Type type, string name, string? prefix = null, string? postfix = null)
    {
        MethodInfo original = AccessTools.DeclaredMethod(type, name)
            ?? throw new MissingMethodException(type.FullName, name);
        _harmony!.Patch(original,
            prefix == null ? null : new HarmonyMethod(typeof(NativeArcadeUI), prefix),
            postfix == null ? null : new HarmonyMethod(typeof(NativeArcadeUI), postfix));
    }

    private static bool ChatCheckPrefix()
    {
        // Chat must not initialize native team controls for our custom room or a panel without a loaded view.
        if (_current?._custom == true) return false;
        var room = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
        return room != null && room._ViewAPI?.Ctrl != null && room.IsActive;
    }

    internal static void Verify(string action, string path)
    {
        var ui = _current ?? throw new InvalidOperationException("Arcade UI not installed");
        if (action == "scroll" && ui.ResolveView(UITeamGamePlaySystem.Instance) != null)
            foreach (var scroll in ui.ResolveView(UITeamGamePlaySystem.Instance)!.GetComponentsInChildren<UnityEngine.UI.ScrollRect>(true))
                if (scroll.horizontal) scroll.horizontalNormalizedPosition = 1;
        if (action is "drag-right" or "drag-left" or "drag-card-right" or "drag-card-left")
        {
            var view = ui.ResolveView(UITeamGamePlaySystem.Instance) ?? throw new InvalidOperationException("Native room view is not ready");
            var scroll = ui.FindCardScroll(view) ?? throw new InvalidOperationException("Native card ScrollRect is not ready");
            ui.RefreshNativeCardScroll(ui._list);
            ui.SimulateCardDrag(scroll, action.EndsWith("right", StringComparison.Ordinal), action.StartsWith("drag-card-", StringComparison.Ordinal));
        }
        if (action == "click") ui.OnCardClick(BlocksGameType);
        if (action == "press-card")
        {
            var cards = ui._list?.field_Private_List_1_UGUI_Variables_0;
            if (cards == null || cards.Count <= ui._originalCount) throw new InvalidOperationException("Custom card is not ready");
            var button = cards[ui._originalCount].GetComponentsInChildren<UGUI_ButtonEvent>(true).First();
            var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
            button.OnPointerDown(pointer); button.OnPointerUp(pointer); button.OnPointerClick(pointer);
        }
        if (action == "press-ddz-card")
        {
            var cards = ui._list?.field_Private_List_1_UGUI_Variables_0;
            int index = ui._originalCount + 1;
            if (cards == null || cards.Count <= index) throw new InvalidOperationException("Doudizhu card is not ready");
            var button = cards[index].GetComponentsInChildren<UGUI_ButtonEvent>(true).First();
            var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current);
            button.OnPointerDown(pointer); button.OnPointerUp(pointer); button.OnPointerClick(pointer);
        }
        if (action == "hall") { ui.Hide(); UIGameSelectSystem.Instance.Open(); }
        if (action == "coop")
        {
            ui.SelectGame(BlocksGameType);
            ui.Hide(); CloseHall();
            UITeamGamePlayManager.Open(UITeamGamePlaySystemDefine.TeamGamePlayEnterType.Default);
            var view = ui.ResolveView(UITeamGamePlaySystem.Instance, true);
            if (view != null) { view.gameObject.SetActive(true); UITeamGamePlaySystem.Instance.SetModels(); view.Set_Create_TeamObj(true); view.Set_CreateTeam_Active(true); view.Set_SelectMap_Active(false); }
        }
        if (action == "coop-ddz")
        {
            ui.SelectGame(DoudizhuGameType);
            ui.Hide(); CloseHall();
            UITeamGamePlayManager.Open(UITeamGamePlaySystemDefine.TeamGamePlayEnterType.Default);
            var view = ui.ResolveView(UITeamGamePlaySystem.Instance, true);
            if (view != null) { view.gameObject.SetActive(true); UITeamGamePlaySystem.Instance.SetModels(); view.Set_Create_TeamObj(true); view.Set_CreateTeam_Active(true); view.Set_SelectMap_Active(false); }
        }
        if (action == "open-ddz")
        {
            ui.SelectGame(DoudizhuGameType);
            ui.OpenCustomRoom();
        }
        if (action == "hide") { ui.Hide(); CloseHall(); }
        if (action == "chat") UIChatSystem.Instance.Open();
        if (action == "chat-close") UIChatSystem.Instance.Close();
        if (action == "create") ui.InvokeAllowed(0);
        if (action == "create-ddz")
        {
            ui.SelectGame(DoudizhuGameType);
            if (!ui.IsOpen) ui.OpenCustomRoom();
            ui.InvokeAllowed(0);
        }
        if (action == "join") ui.InvokeAllowed(1);
        if (action == "start") ui.InvokeAllowed(2);
        if (action == "leave") ui.LeaveRequested?.Invoke();
        var hall = UIGameSelectSystem.Instance;
        var room = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
        var report = new JObject {
            ["custom"] = ui._custom, ["selectedGameType"] = ui.SelectedGameType,
            ["gameTitle"] = ui.CurrentGameTitle, ["maxPlayers"] = ui.CurrentMaxPlayers,
            ["hallActive"] = hall != null && hall.IsActive,
            ["roomActive"] = room != null && room.IsActive,
            ["viewReady"] = room?._ViewAPI != null, ["status"] = ui._status,
            ["cardIndex"] = ui._originalCount, ["ddzCardIndex"] = ui._originalCount + 1, ["listReady"] = ui._list != null,
            ["createAllowed"] = ui.Allowed(0), ["joinAllowed"] = ui.Allowed(1), ["startAllowed"] = ui.Allowed(2),
            ["state"] = ui._state?.DeepClone(),
            ["membersOnly"] = ui._membersOnly, ["localHeadId"] = LocalHeadId,
            ["roomViews"] = new JArray(UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true).Where(v => v.gameObject.scene.IsValid()).Select(v => new JObject {
                ["pointer"] = v.Pointer.ToString(), ["active"] = v.gameObject.activeInHierarchy,
                ["nodes"] = new JArray(v.GetComponentsInChildren<Transform>(true).Select(t => new JObject {
                    ["path"] = RoomNodePath(t, v.transform), ["active"] = t.gameObject.activeInHierarchy, ["self"] = t.gameObject.activeSelf,
                    ["text"] = t.GetComponent<Il2CppTMPro.TMP_Text>()?.text,
                    ["sprite"] = t.GetComponent<UnityEngine.UI.Image>()?.sprite?.name
                }))
            })),
            ["chatActive"] = SingletonMonoUI<UIChatSystem>._Instance?.IsActive,
            ["chatViewReady"] = SingletonMonoUI<UIChatSystem>._Instance?._ViewAPI != null,
            ["cards"] = ui.CardGeometry(),
            ["scrolls"] = room?._ViewAPI == null ? null : new JArray(room._ViewAPI.GetComponentsInChildren<UnityEngine.UI.ScrollRect>(true).Select(ScrollGeometry))
        };
        System.IO.File.WriteAllText(path, report.ToString());
    }

    private UIResLoader? _viewLoader;
    private GameObject? _fallbackRoot;
    private UI_TeamGamePlay_ViewAPI? ResolveView(UITeamGamePlaySystem system, bool load = false)
    {
        if (system._ViewAPI != null) return system._ViewAPI;
        var views = UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true);
        var view = views.FirstOrDefault(v => v.Ctrl != null);
        if (view == null && load)
        {
            // UIResLoader can return a new active scene instance. Adopt only a root
            // absent before the load; assets and pre-existing scene objects are cloned.
            var existing = new HashSet<IntPtr>(views.Select(v => v.gameObject.Pointer));
            _viewLoader ??= UIResLoader.Allocate();
            var resource = _viewLoader.GetGameObject("Assets/ResBundle/UI/UI_Root_TeamGamePlay/Processed/UI_Root_TeamGamePlay.prefab");
            var root = resource == null ? null : resource.scene.IsValid() && !existing.Contains(resource.Pointer)
                ? resource : UnityEngine.Object.Instantiate(resource);
            if (root != null)
            {
                _fallbackRoot = root;
                root.transform.SetParent(UIMainSystem.Instance.ViewAPI.transform.parent, false);
                view = root.GetComponent<UI_TeamGamePlay_ViewAPI>();
                view.Init();
            }
        }
        if (view != null) system._ViewAPI = view;
        return view;
    }
    private IntPtr _boundCardsCtrl;
    private int _cardsReadyFrame;
    private float _nextCardsCheck;
    private void TickCards()
    {
        if (_disposed || _writingCard || Time.unscaledTime < _nextCardsCheck) return;
        _nextCardsCheck = Time.unscaledTime + .2f;
        try
        {
            var room = UITeamGamePlaySystem.Instance;
            if (_custom)
            {
                // Native async loading may replace the fallback view after OpenUI returns.
                if (Owns(room) && room._ViewAPI != null)
                {
                    HideOtherRoomViews(room._ViewAPI);
                    if (_renderedView != room._ViewAPI.Pointer) RenderRoom(room);
                }
                return;
            }
            var view = ResolveView(room);
            var ctrl = view != null && view.gameObject.activeInHierarchy ? view.Ctrl : null;
            if (ctrl == null) { _cardsReadyFrame = 0; return; }
            var cards = ctrl.field_Private_List_1_UGUI_Variables_0;
            if (cards == null || cards.Count < 2 || cards[0] == null || cards[1] == null || !cards[0].gameObject.activeInHierarchy) return;
            if (_list == null || _list.Pointer != ctrl.Pointer)
            {
                _list = ctrl; _boundCardsCtrl = IntPtr.Zero; _cardsReadyFrame = 0;
            }
            if (_boundCardsCtrl == ctrl.Pointer && cards.Count > _originalCount + 1 &&
                cards[_originalCount] != null && cards[_originalCount + 1] != null &&
                cards[_originalCount].gameObject.name == "ArcadeNativeCoopCard" &&
                cards[_originalCount + 1].gameObject.name == "ArcadeNativeDoudizhuCard")
            {
                RefreshNativeCardScroll(ctrl);
                return;
            }
            // Native IL2CPP population can bypass managed method detours. Wait for
            // its asynchronous view load, then bind from the real live controller.
            if (_cardsReadyFrame == 0) { _cardsReadyFrame = Time.frameCount; return; }
            if (Time.frameCount <= _cardsReadyFrame + 2) return;
            if (_originalCount == 0) _originalCount = 2;
            if (cards.Count < _originalCount + 2)
            {
                _writingCard = true;
                try { ctrl.Set_CreateTeam_ListCount(_originalCount + 2); }
                finally { _writingCard = false; }
            }
            BindCard(ctrl, "SetUI complete");
            _boundCardsCtrl = ctrl.Pointer;
        }
        catch (Exception ex)
        {
            _nextCardsCheck = Time.unscaledTime + 3;
            Debug.LogError("[Arcade] Deferred card bind: " + ex);
        }
    }

    private static void ListCountPrefix(UI_TeamGamePlay_ViewCtrl __instance, ref int __0)
    {
        var ui = _current;
        if (ui == null || ui._disposed || ui._writingCard || ui._custom) return;
        ui._list = __instance;
        ui._originalCount = Math.Max(0, __0);
        __0 = ui._originalCount + 2;
    }

    private static void ListCountPostfix(UI_TeamGamePlay_ViewCtrl __instance)
    {
        // Also cover a native list refresh outside SetUI. The final SetUI postfix rebinds
        // after the caller has finished populating/recycling its original cards.
        var ui = _current;
        if (ui == null || ui._disposed || ui._writingCard || ui._custom) return;
        ui.BindCard(__instance, "ListCount");
    }

    private static void NativeCardInfoPostfix(UI_TeamGamePlay_ViewCtrl __instance, int __0)
    {
        var ui = _current;
        if (ui == null || ui._disposed || ui._custom || ui._writingCard || __0 != ui._originalCount - 1) return;
        ui.BindCard(__instance, "SetUI complete");
    }

    private static void HallSetUIPostfix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui == null || ui._disposed || ui._writingCard || ui._custom || __instance._ViewAPI == null) return;
        var ctrl = __instance._ViewAPI.Ctrl;
        if (ctrl == null || ui._list == null || ctrl.Pointer != ui._list.Pointer) return;
        ui.BindCard(ctrl, "SetUI complete");
    }

    private void BindCard(UI_TeamGamePlay_ViewCtrl ctrl, string stage)
    {
        if (_writingCard || _disposed) return;
        _writingCard = true;
        try
        {
            // Append at N and N+1: all original cards retain their native indices 0..N-1.
            _cardCallback ??= Callback(() => OnCardClick(BlocksGameType));
            _ddzCardCallback ??= Callback(() => OnCardClick(DoudizhuGameType));
            if (stage == "SetUI complete") { EnsureNativeCard(ctrl, _originalCount); EnsureNativeCard(ctrl, _originalCount + 1); }
            ctrl.Set_CreateTeam_ListItem_Info(_originalCount, CardSprite(), false, "2-16", "消失方块", "当前频道");
            ctrl.Set_CreateTeam_ListItem_Button(_originalCount, _cardCallback, null);
              ctrl.Set_CreateTeam_ListItem_Info(_originalCount + 1, DoudizhuCardSprite(), false, "3人", "斗地主", "当前频道");
             ctrl.Set_CreateTeam_ListItem_Button(_originalCount + 1, _ddzCardCallback, null);
             if (stage == "SetUI complete") { MatchNativeCardGeometry(ctrl, _originalCount); MatchNativeCardGeometry(ctrl, _originalCount + 1); }
             if (stage == "SetUI complete") RefreshNativeCardScroll(ctrl);
             Debug.Log($"[Arcade] Cards bound: stage={stage}, indexes={_originalCount},{_originalCount + 1}, ctrl={ctrl.Pointer}");
        }
        catch (Exception ex) { Debug.LogError($"[Arcade] Native card ({stage}, index={_originalCount}): {ex}"); }
        finally { _writingCard = false; }
    }

    private JArray CardGeometry()
    {
        var result = new JArray();
        var cards = _list?.field_Private_List_1_UGUI_Variables_0;
        if (cards == null) return result;
        foreach (var card in cards)
        {
            if (card == null || card.gameObject == null) continue;
            var nodes = new JArray();
            foreach (var r in card.GetComponentsInChildren<RectTransform>(true))
                nodes.Add(new JObject { ["name"] = r.gameObject.name, ["pos"] = r.localPosition.ToString(), ["scale"] = r.localScale.ToString(), ["size"] = r.sizeDelta.ToString(), ["rect"] = r.rect.ToString(),
                    ["anchorMin"] = r.anchorMin.ToString(), ["anchorMax"] = r.anchorMax.ToString(), ["pivot"] = r.pivot.ToString() });
            var content = card.GetComponentInParent<UnityEngine.UI.ScrollRect>()?.content;
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
            card.GetComponent<RectTransform>().GetWorldCorners(corners);
            result.Add(new JObject { ["name"] = card.gameObject.name, ["nodes"] = nodes,
                ["parent"] = card.transform.parent?.name, ["parentLocalPosition"] = card.transform.parent?.localPosition.ToString(),
                ["contentPosition"] = content?.InverseTransformPoint(card.transform.position).ToString(),
                ["contentCorners"] = content == null ? null : new JArray(corners.Select(c => {
                    var p = content.InverseTransformPoint(c); return new JObject { ["x"] = p.x, ["y"] = p.y };
                })),
                ["dragBindings"] = new JArray(card.GetComponentsInChildren<UGUI_ButtonExtra>(true).Select(e => new JObject {
                    ["name"] = e.gameObject.name, ["enabled"] = e.enabled, ["scrollType"] = e.field_Public_ScrollType_0.ToString(),
                    ["scroll"] = e.field_Public_ScrollRect_0?.Pointer.ToString()
                }))
            });
        }
        return result;
    }

    private void EnsureNativeCard(UI_TeamGamePlay_ViewCtrl ctrl, int index)
    {
        var cards = ctrl.field_Private_List_1_UGUI_Variables_0;
        if (cards == null || index < 1 || cards.Count <= index) return;
        var old = cards[index];
        string expectedName = index == _originalCount ? "ArcadeNativeCoopCard" : "ArcadeNativeDoudizhuCard";
        if (old.gameObject.name == expectedName) return;
        // Extra native list slots use a fallback template. Clone the authored native
        // card so its frame, labels and button geometry match the existing entries.
        var clone = UnityEngine.Object.Instantiate(cards[0].gameObject, old.transform.parent);
        clone.name = expectedName;
        foreach (var button in clone.GetComponentsInChildren<UnityEngine.UI.Button>(true))
            button.onClick.RemoveAllListeners();
        cards[index] = clone.GetComponent<UGUI_Variables>();
        old.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(old.gameObject);
    }

    private void MatchNativeCardGeometry(UI_TeamGamePlay_ViewCtrl ctrl, int index)
    {
        var cards = ctrl.field_Private_List_1_UGUI_Variables_0;
        if (cards == null || index < 1 || cards.Count <= index) return;
        var source = cards[0].GetComponent<RectTransform>();
        var target = cards[index].GetComponent<RectTransform>();
        // SetItemInfo can apply SetNativeSize from the artwork. Preserve the
        // authored card geometry after assigning it, including text anchors.
        CopyCardRect(source, target, false);
        CopyCardChildren(source, target);
        var second = cards[1].GetComponent<RectTransform>();
        var content = cards[0].GetComponentInParent<UnityEngine.UI.ScrollRect>()?.content;
        if (content != null)
        {
            var firstPosition = content.InverseTransformPoint(source.position);
            var secondPosition = content.InverseTransformPoint(second.position);
            target.position = content.TransformPoint(firstPosition + (secondPosition - firstPosition) * index);
        }
        if (target.parent.Pointer == second.parent.Pointer) target.SetSiblingIndex(second.GetSiblingIndex() + index - 1);
        target.gameObject.SetActive(true);
    }

    private static void CopyCardRect(RectTransform source, RectTransform target, bool position)
    {
        target.anchorMin = source.anchorMin; target.anchorMax = source.anchorMax;
        target.pivot = source.pivot; target.sizeDelta = source.sizeDelta;
        target.localScale = source.localScale; target.localRotation = source.localRotation;
        if (position) target.anchoredPosition3D = source.anchoredPosition3D;
    }

    private static void CopyCardChildren(Transform source, Transform target)
    {
        for (int i = 0; i < source.childCount && i < target.childCount; i++)
        {
            var s = source.GetChild(i); var t = target.GetChild(i);
            var sr = s.TryCast<RectTransform>(); var tr = t.TryCast<RectTransform>();
            if (sr != null && tr != null) CopyCardRect(sr, tr, true);
            CopyCardChildren(s, t);
        }
    }

    private UnityEngine.UI.ScrollRect? FindCardScroll(UI_TeamGamePlay_ViewAPI view)
    {
        var cards = _list?.field_Private_List_1_UGUI_Variables_0;
        if (cards == null || cards.Count == 0 || cards[0] == null) return null;
        return view.GetComponentsInChildren<UnityEngine.UI.ScrollRect>(true)
            .FirstOrDefault(s => s.content != null && cards[0].transform.IsChildOf(s.content));
    }

    private static JObject ScrollGeometry(UnityEngine.UI.ScrollRect scroll)
    {
        var content = scroll.content;
        var grid = content?.GetComponent<UnityEngine.UI.GridLayoutGroup>();
        var fitter = content?.GetComponent<UnityEngine.UI.ContentSizeFitter>();
        return new JObject {
            ["horizontal"] = scroll.horizontal, ["vertical"] = scroll.vertical, ["position"] = scroll.horizontalNormalizedPosition,
            ["movementType"] = scroll.movementType.ToString(), ["content"] = content?.rect.ToString(),
            ["contentWidth"] = content?.rect.width, ["contentHeight"] = content?.rect.height,
            ["contentSizeDelta"] = content?.sizeDelta.ToString(), ["contentAnchorMin"] = content?.anchorMin.ToString(),
            ["contentAnchorMax"] = content?.anchorMax.ToString(), ["contentAnchoredPosition"] = content?.anchoredPosition.ToString(),
            ["viewport"] = scroll.viewport?.rect.ToString(), ["viewportWidth"] = scroll.viewport?.rect.width, ["viewportHeight"] = scroll.viewport?.rect.height,
            ["grid"] = grid == null ? null : new JObject {
                ["enabled"] = grid.enabled, ["constraint"] = grid.constraint.ToString(), ["constraintCount"] = grid.constraintCount,
                ["startAxis"] = grid.startAxis.ToString(), ["cellSize"] = grid.cellSize.ToString(), ["spacing"] = grid.spacing.ToString(),
                ["childAlignment"] = grid.childAlignment.ToString(), ["paddingLeft"] = grid.padding.left, ["paddingRight"] = grid.padding.right,
                ["paddingTop"] = grid.padding.top, ["paddingBottom"] = grid.padding.bottom
            },
            ["fitter"] = fitter == null ? null : new JObject {
                ["enabled"] = fitter.enabled, ["horizontalFit"] = fitter.horizontalFit.ToString(), ["verticalFit"] = fitter.verticalFit.ToString()
            }
        };
    }

    private readonly Dictionary<IntPtr, (UGUI_ButtonExtra extra, UGUI_ButtonExtra.ScrollType type, UnityEngine.UI.ScrollRect? scroll)> _cardDragBindings = new();
    private UnityEngine.UI.ScrollRect? _cardScroll;
    private Vector2 _cardContentSize, _cardContentAnchorMax;
    private bool _cardScrollHorizontal, _cardScrollVertical;
    private UnityEngine.UI.ScrollRect.MovementType _cardMovement;
    private UnityEngine.UI.GridLayoutGroup? _cardGrid;
    private UnityEngine.UI.GridLayoutGroup.Constraint _cardGridConstraint;
    private UnityEngine.UI.GridLayoutGroup.Axis _cardGridAxis;
    private int _cardGridConstraintCount, _cardGridPaddingRight;
    private bool _cardGridEnabled;
    private UnityEngine.UI.ContentSizeFitter? _cardFitter;
    private UnityEngine.UI.ContentSizeFitter.FitMode _cardHorizontalFit, _cardVerticalFit;
    private bool _cardFitterEnabled;

    private void RefreshNativeCardScroll(UI_TeamGamePlay_ViewCtrl? ctrl)
    {
        var cards = ctrl?.field_Private_List_1_UGUI_Variables_0;
        if (cards == null || cards.Count < _originalCount + 2 || _originalCount < 2) return;
        var scroll = cards[0].GetComponentInParent<UnityEngine.UI.ScrollRect>();
        var content = scroll?.content;
        if (scroll == null || content == null || !cards[_originalCount + 1].transform.IsChildOf(content)) return;
        if (_cardScroll == null || _cardScroll.Pointer != scroll.Pointer)
        {
            RestoreNativeCardScroll();
            _cardScroll = scroll;
            _cardContentSize = content.sizeDelta; _cardContentAnchorMax = content.anchorMax;
            _cardScrollHorizontal = scroll.horizontal; _cardScrollVertical = scroll.vertical; _cardMovement = scroll.movementType;
            _cardGrid = content.GetComponent<UnityEngine.UI.GridLayoutGroup>();
            if (_cardGrid != null)
            {
                _cardGridConstraint = _cardGrid.constraint; _cardGridConstraintCount = _cardGrid.constraintCount;
                _cardGridAxis = _cardGrid.startAxis; _cardGridPaddingRight = _cardGrid.padding.right; _cardGridEnabled = _cardGrid.enabled;
            }
            _cardFitter = content.GetComponent<UnityEngine.UI.ContentSizeFitter>();
            if (_cardFitter != null)
            {
                _cardHorizontalFit = _cardFitter.horizontalFit; _cardVerticalFit = _cardFitter.verticalFit;
                _cardFitterEnabled = _cardFitter.enabled;
            }
        }
        // The native grid wraps the fourth card into a second row and its fitter
        // then restores a narrow/tall content rect after any manual width change.
        // Make that same grid and fitter produce the desired single row instead.
        if (_cardGrid != null)
        {
            _cardGrid.constraint = UnityEngine.UI.GridLayoutGroup.Constraint.FixedRowCount;
            _cardGrid.constraintCount = 1;
            _cardGrid.startAxis = UnityEngine.UI.GridLayoutGroup.Axis.Horizontal;
            if (_cardGrid.padding.right != _cardGridPaddingRight + 24)
                _cardGrid.padding = new RectOffset(_cardGrid.padding.left, _cardGridPaddingRight + 24, _cardGrid.padding.top, _cardGrid.padding.bottom);
            _cardGrid.enabled = true;
            if (_cardFitter != null)
            {
                _cardFitter.horizontalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
                _cardFitter.verticalFit = UnityEngine.UI.ContentSizeFitter.FitMode.PreferredSize;
                _cardFitter.enabled = true;
            }
        }
        // SetCount and SetItemInfo can precede the native canvas layout pass.
        // Resolve it before copying the authored step, including nested slots.
        UnityEngine.UI.LayoutRebuilder.ForceRebuildLayoutImmediate(content);
        var firstPosition = content.InverseTransformPoint(cards[0].transform.position);
        var secondPosition = content.InverseTransformPoint(cards[1].transform.position);
        if (Mathf.Abs(secondPosition.x - firstPosition.x) < 1f) return;
        MatchNativeCardGeometry(ctrl!, _originalCount);
        MatchNativeCardGeometry(ctrl!, _originalCount + 1);
        float right = content.rect.xMin;
        var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
        for (int i = 0; i < _originalCount + 2; i++)
        {
            var card = cards[i];
            if (card == null) continue;
            card.GetComponent<RectTransform>().GetWorldCorners(corners);
            foreach (var corner in corners) right = Mathf.Max(right, content.InverseTransformPoint(corner).x);
            // EventTrigger on the card consumes Unity's drag events before they
            // reach the parent ScrollRect. Use the game's own forwarding component
            // for all four buttons, preserving their native click/press callbacks.
            foreach (var button in card.GetComponentsInChildren<UGUI_ButtonEvent>(true))
            {
                var extra = button.GetComponent<UGUI_ButtonExtra>();
                if (extra == null) continue;
                if (!_cardDragBindings.ContainsKey(extra.Pointer))
                    _cardDragBindings[extra.Pointer] = (extra, extra.field_Public_ScrollType_0, extra.field_Public_ScrollRect_0);
                extra.field_Public_ScrollRect_0 = scroll;
                extra.field_Public_ScrollType_0 = UGUI_ButtonExtra.ScrollType.ScrollDrag;
            }
        }
        // Pin horizontal anchors before SetSize so future viewport resizes cannot
        // subtract the authored width. Keep the current scroll offset on refresh.
        var offset = content.anchoredPosition;
        float width = Mathf.Ceil(right - content.rect.xMin + (_cardGrid?.padding.right ?? 24));
        if (Mathf.Abs(content.rect.width - width) > .5f || content.anchorMax.x != content.anchorMin.x)
        {
            // Resizing a parent shifts centered anchors. Preserve all four card
            // world positions, including cards hosted by separate native slots.
            var positions = new List<(Transform card, Vector3 position)>();
            for (int i = 0; i < _originalCount + 2; i++) positions.Add((cards[i].transform, cards[i].transform.position));
            content.anchorMax = new Vector2(content.anchorMin.x, content.anchorMax.y);
            content.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, width);
            foreach (var entry in positions) entry.card.position = entry.position;
        }
        content.anchoredPosition = offset;
        scroll.horizontal = true; scroll.vertical = false;
        scroll.movementType = UnityEngine.UI.ScrollRect.MovementType.Clamped;
    }

    private void RestoreNativeCardScroll()
    {
        foreach (var binding in _cardDragBindings.Values)
            if (binding.extra != null) { binding.extra.field_Public_ScrollType_0 = binding.type; binding.extra.field_Public_ScrollRect_0 = binding.scroll; }
        _cardDragBindings.Clear();
        if (_cardGrid != null)
        {
            _cardGrid.constraint = _cardGridConstraint; _cardGrid.constraintCount = _cardGridConstraintCount;
            _cardGrid.startAxis = _cardGridAxis;
            _cardGrid.padding = new RectOffset(_cardGrid.padding.left, _cardGridPaddingRight, _cardGrid.padding.top, _cardGrid.padding.bottom);
            _cardGrid.enabled = _cardGridEnabled;
        }
        if (_cardFitter != null)
        {
            _cardFitter.horizontalFit = _cardHorizontalFit; _cardFitter.verticalFit = _cardVerticalFit;
            _cardFitter.enabled = _cardFitterEnabled;
        }
        _cardGrid = null; _cardFitter = null;
        if (_cardScroll != null)
        {
            if (_cardScroll.content != null) { _cardScroll.content.anchorMax = _cardContentAnchorMax; _cardScroll.content.sizeDelta = _cardContentSize; }
            _cardScroll.horizontal = _cardScrollHorizontal; _cardScroll.vertical = _cardScrollVertical; _cardScroll.movementType = _cardMovement;
        }
        _cardScroll = null;
    }

    private void SimulateCardDrag(UnityEngine.UI.ScrollRect scroll, bool right, bool fromCard)
    {
        var viewport = scroll.viewport ?? scroll.GetComponent<RectTransform>();
        var canvas = scroll.GetComponentInParent<Canvas>();
        var camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
        var center = RectTransformUtility.WorldToScreenPoint(camera, viewport.TransformPoint(viewport.rect.center));
        var farEdge = RectTransformUtility.WorldToScreenPoint(camera, viewport.TransformPoint(viewport.rect.center + Vector2.right * (scroll.content.rect.width + viewport.rect.width)));
        var delta = new Vector2(Mathf.Abs(farEdge.x - center.x) * (right ? -1 : 1), 0);
        var pointer = new UnityEngine.EventSystems.PointerEventData(UnityEngine.EventSystems.EventSystem.current) {
            button = UnityEngine.EventSystems.PointerEventData.InputButton.Left,
            position = center, pressPosition = center, pointerId = -1, useDragThreshold = false
        };
        var raycaster = scroll.GetComponentInParent<UnityEngine.UI.GraphicRaycaster>();
        if (raycaster != null)
            pointer.pointerPressRaycast = new UnityEngine.EventSystems.RaycastResult { module = raycaster, gameObject = viewport.gameObject };
        UGUI_ButtonExtra? extra = null;
        if (fromCard)
        {
            var cards = _list!.field_Private_List_1_UGUI_Variables_0;
            var card = cards[right ? 0 : _originalCount + 1];
            extra = card.GetComponentsInChildren<UGUI_ButtonExtra>(true).FirstOrDefault(e => e.enabled && e.field_Public_ScrollRect_0?.Pointer == scroll.Pointer)
                ?? throw new InvalidOperationException("Native card drag forwarding is not ready");
        }
        scroll.OnInitializePotentialDrag(pointer);
        if (extra != null) extra.OnBeginDrag(pointer); else scroll.OnBeginDrag(pointer);
        for (int i = 1; i <= 12; i++)
        {
            pointer.delta = delta / 12; pointer.position = center + delta * (i / 12f);
            if (extra != null) extra.OnDrag(pointer); else scroll.OnDrag(pointer);
        }
        if (extra != null) extra.OnEndDrag(pointer); else scroll.OnEndDrag(pointer);
        scroll.StopMovement();
    }

    private void OnCardClick(string gameType)
    {
        if (_disposed || _openingCard || _lastCardClickFrame == Time.frameCount) return;
        // The native hall can be reopened while the previous room remains allocated.
        // Always allow re-entry from the hall instead of treating an allocated view as visible.
        _lastCardClickFrame = Time.frameCount;
        _openingCard = true;
        Debug.Log($"[Arcade] Card click entered: gameType={gameType}, frame={_lastCardClickFrame}");
        try { SelectGame(gameType); OpenCustomRoom(); }
        finally { _openingCard = false; }
    }

    private Callback<Il2CppSystem.Object> Callback(Action action)
    {
        Callback<Il2CppSystem.Object> callback = new Action<Il2CppSystem.Object>(_ =>
        {
            if (_disposed) return;
            try { action(); } catch (Exception ex) { Debug.LogError("[Arcade] Native UI: " + ex); }
        });
        _callbacks.Add(callback); // Keep managed/native delegate bridges alive until the UI is removed.
        return callback;
    }

    private static void CloseHall()
    {
        var hall = SingletonMonoUI<UIGameSelectSystem>._Instance;
        if (hall != null && hall.IsActive) hall.Close();
        // Close may update only system state in this build, leaving the scene mask visible.
        foreach (var view in UnityEngine.Object.FindObjectsOfType<UI_GameSelect_ViewAPI>(true))
            if (view.gameObject.scene.IsValid()) view.gameObject.SetActive(false);
    }

    private static float _nextCarryHallCheck;
    internal static void SuppressCarryHall(bool force = false)
    {
        if (!force && Time.unscaledTime < _nextCarryHallCheck) return;
        _nextCarryHallCheck = Time.unscaledTime + .2f;
        // Native panel-ready callbacks can activate the prefab after the close request.
        // Called only while our carry HUD or active match owns the presentation.
        foreach (var view in UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true))
            if (view.gameObject.scene.IsValid() && view.gameObject.activeInHierarchy)
                view.gameObject.SetActive(false);
    }

    internal void OpenCustomRoom(bool membersOnly = false)
    {
        _membersOnly = membersOnly;
        _custom = true;
        _roomOwner = IntPtr.Zero;
        try
        {
            var system = UITeamGamePlaySystem.Instance;
            if (system == null) throw new InvalidOperationException("SingletonMonoUI<UITeamGamePlaySystem>._Instance is unavailable.");
            _roomOwner = system.Pointer;
            Debug.Log($"[Arcade] OpenUI before: owner={_roomOwner}, active={system.IsActive}, viewReady={system._ViewAPI != null}, enter=Default");
            // Close the hall before opening its sibling panel so its input mask cannot cover the room.
            CloseHall();
            system.OpenUI(UITeamGamePlaySystemDefine.TeamGamePlayEnterType.Default);
            // Native OpenUI can close/reinitialize an already allocated panel. Reclaim it after that transition.
            _custom = true;
            _roomOwner = system.Pointer;
            Debug.Log($"[Arcade] OpenUI returned: owner={_roomOwner}, active={system.IsActive}, viewReady={system._ViewAPI != null}");
            var liveView = ResolveView(system, true);
            if (liveView != null) { liveView.gameObject.SetActive(true); RenderRoom(system); }
            _open();
            Debug.Log("[Arcade] Room open request complete; an unloaded native panel will render on OnReady.");
        }
        catch (Exception ex)
        {
            Debug.LogError("[Arcade] OpenCustomRoom failed: " + ex);
            // A failed asynchronous/open transition must not leave an active panel with no view.
            var failedRoom = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
            if (failedRoom != null && failedRoom.Pointer == _roomOwner)
            {
                try { failedRoom.Close(); } catch (Exception closeError) { Debug.LogError("[Arcade] Room cleanup: " + closeError); }
            }
            _custom = false;
            _roomOwner = IntPtr.Zero;
            throw;
        }
    }

    private bool Owns(UITeamGamePlaySystem system) => _custom && !_disposed && system.Pointer == _roomOwner;

    private static void HideOtherRoomViews(UI_TeamGamePlay_ViewAPI? keep = null)
    {
        foreach (var candidate in UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true))
            if (candidate.gameObject.scene.IsValid() && (keep == null || candidate.Pointer != keep.Pointer))
                candidate.gameObject.SetActive(false);
    }

    private void RenderRoom(UITeamGamePlaySystem system)
    {
        var view = system._ViewAPI;
        if (view == null) return;
        HideOtherRoomViews(view);
        _renderedView = view.Pointer;
        view.Set_TeamGamePlay_ButtonClose(Callback(() => { _custom = false; system.CloseUI(); }), null);
        view.Set_Create_TeamObj(true);
        view.Set_CreateTeam_Active(false);
        view.Set_ShopBtn_Active(false);
        view.Set_SelectMap_Title(CurrentGameTitle);
        view.Set_TeamName(CurrentGameTitle + " · 自定义房间");
        view.Set_EditNameBtn_Active(false);
        view.Set_TiteChange_Active(false);
        view.Set_SelectMap_MapActive(false);
        view.Set_SelectMapInfoChange_ButtonActive(false);
        view.Set_SelectMapCreaten_Button(Callback(() => InvokeAllowed(0)), null);
        view.Set_SelectMapCreaten_AddTeam_Button(Callback(() => InvokeAllowed(1)), null);
        view.Set_SelectMapCreaten_Start_Button(Callback(() => InvokeAllowed(2)), null);
        view.Set_SelectMapInfo_PlayListtExitBtn(Callback(() =>
        {
            if (IsMember && LeaveRequested != null) LeaveRequested();
        }), null);
        view.Set_SelectMapCreaten_Call(false, false);
        view.Set_SelectMapInfo_PlayListDisbandBtnActive(false);
        RenderState(view);
        Debug.Log($"[Arcade] RenderRoom complete: owner={system.Pointer}, status={_status}");
    }

    private static string RoomGameType(JObject room) => (string?)room["gameType"] ?? BlocksGameType;
    private static int RoomMaxPlayers(JObject room) => RoomGameType(room) == DoudizhuGameType ? DoudizhuMaxPlayers :
        Math.Min(BlocksMaxPlayers, Math.Max(2, (int?)room["maxPlayers"] ?? BlocksMaxPlayers));
    private bool Exists => (bool?)_state?["exists"] == true && RoomGameType(_state!) == SelectedGameType;
    private string Phase => (string?)_state?["phase"] ?? "idle";
    private int PlayerCount => (_state?["players"] as JArray)?.OfType<JObject>().Count() ?? Math.Max(0, (int?)_state?["playerCount"] ?? 0);
    private JObject[] Players => Exists ? (_state?["players"] as JArray)?.OfType<JObject>().Take(CurrentMaxPlayers).ToArray() ?? Array.Empty<JObject>() : Array.Empty<JObject>();
    private bool IsMember => _selfId.Length > 0 && Players.Any(p => (string?)p["id"] == _selfId);
    private bool IsHost => _selfId.Length > 0 && (string?)_state?["hostId"] == _selfId;
    private bool Allowed(int operation) => _status.Length == 0 && _state != null && (operation == 0 ? !Exists :
        operation == 1 ? Exists && Phase == "lobby" && !IsMember && PlayerCount < CurrentMaxPlayers :
        Exists && Phase == "lobby" && IsHost && IsMember && (IsDoudizhu ? PlayerCount == DoudizhuMaxPlayers : PlayerCount >= 2));

    private void InvokeAllowed(int operation)
    {
        // Check the latest snapshot again so stale/persistent native button events cannot submit an invalid request.
        if (!Allowed(operation)) return;
        if (operation == 1 && JoinRequestedMatch != null)
        {
            string match = (string?)_state?["matchId"] ?? _selectedMatch;
            if (match.Length > 0) JoinRequestedMatch(match);
            return;
        }
        (operation == 0 ? _create : operation == 1 ? _join : _start)();
    }

    private void RenderState(UI_TeamGamePlay_ViewAPI view)
    {
        RenderDirectory(view);
        var players = Exists ? Players : Array.Empty<JObject>();
        int playerCount = Exists ? PlayerCount : 0;
        string hostId = (string?)_state?["hostId"] ?? "";
        string hostName = (string?)players.FirstOrDefault(p => (string?)p["id"] == hostId)?["nick"] ?? "";
        if (hostName.Length == 0 && Exists) hostName = (string?)_state?["hostName"] ?? "";
        string phaseText = _status.Length > 0 ? Plain(_status) : _state == null ? "正在连接房间…" : !Exists ? "尚无房间，创建后邀请同频道玩家加入" :
            Phase == "lobby" ? IsDoudizhu && playerCount != DoudizhuMaxPlayers ? "需要正好3人方可开始" : !IsDoudizhu && playerCount < 2 ? "等待至少2人加入" : IsHost ? "所有玩家已加入，可以开始" : "等待房主开始" :
            Phase == "bidding" ? "正在叫地主" : Phase == "playing" ? "正在出牌" : Phase == "finished" ? "牌局结束" : Phase == "cancelled" ? "牌局已取消" :
            Phase == "running" ? "比赛进行中" : Phase == "podium" ? "比赛结束 · 颁奖中" : "等待房间状态";
        string description = phaseText + (IsDoudizhu ? "\n规则：叫地主出牌，率先出完获胜" : "") + (hostName.Length == 0 ? "" : "\n房主：" + Plain(hostName));
        view.Set_SelectMap_Title(CurrentGameTitle);
        view.Set_TeamName(Exists ? CurrentGameTitle + " · " + Plain(hostName) + "的房间" : CurrentGameTitle + " · 创建 / 加入");
        view.Set_SelectMapInfo_Info(null, null, CurrentGameTitle, playerCount + "/" + CurrentMaxPlayers + "人", description);
        view.Set_SelectMap_PlayListActive(Exists);
        view.Set_SelectMap_PlayListNum(playerCount + "/" + CurrentMaxPlayers);
        view.Set_SelectMapInfo_PlayListCount(players.Length);
        for (int index = 0; index < players.Length; index++)
        {
            var player = players[index];
            string id = (string?)player["id"] ?? "";
            string name = Plain((string?)player["nick"] ?? "玩家");
            // Native cells are compact; state already has its own native indicator.
            view.Set_SelectMapInfo_PlayList_Info(index, PlayerAvatar(player), name + (id == _selfId ? "（我）" : ""), null);
            view.Set_SelectMapInfo_PlayList_Stage(index, IsDoudizhu || Phase == "lobby" || (bool?)player["alive"] == true, false);
        }
        view.Set_SelectMapCreaten_ButtonActive(Allowed(0), false, false);
        view.Set_SelectMapCreaten_AddTeam(Allowed(1));
        view.Set_SelectMapCreaten_Start(!_membersOnly && Allowed(2));
        view.Set_SelectMapInfo_PlayListtExitBtnActive(IsMember && LeaveRequested != null && Phase != "podium");
        // NowMapActive toggles both the room and its outer description in this build.
        // Override the description and map browser afterwards; keep native member controls.
        view.Set_SelectMap_NowMapActive(true);
        view.Set_SelectMap_Active(!_membersOnly);
        view.Set_Select_MapInfo_Active(!_membersOnly);
    }

    private static string RoomNodePath(Transform node, Transform root) => node.Pointer == root.Pointer || node.parent == null ? node.name : RoomNodePath(node.parent, root) + "/" + node.name;
    private static string Plain(string text) => text.Replace("<", "＜").Replace(">", "＞").Replace("\n", " ").Replace("\r", " ");

    private static void RoomReadyPostfix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui == null || !ui.Owns(__instance)) return;
        Debug.Log($"[Arcade] Room OnReady entered: owner={__instance.Pointer}, viewReady={__instance._ViewAPI != null}");
        try { ui.RenderRoom(__instance); }
        catch (Exception ex) { Debug.LogError("[Arcade] Native room: " + ex); }
        // Native initialization must complete before replacing room callbacks and content.
    }
    private static bool CreatePrefix(UITeamGamePlaySystem __instance) => Route(__instance, 0);
    private static bool JoinPrefix(UITeamGamePlaySystem __instance) => Route(__instance, 1);
    private static bool StartPrefix(UITeamGamePlaySystem __instance) => Route(__instance, 2);
    private static bool Route(UITeamGamePlaySystem system, int operation)
    {
        var ui = _current;
        if (ui == null || !ui.Owns(system)) return true;
        try { ui.InvokeAllowed(operation); }
        catch (Exception ex) { Debug.LogError("[Arcade] Room callback: " + ex); }
        return false;
    }
    private static bool LeavePrefix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui == null || !ui.Owns(__instance)) return true;
        try { if (ui.IsMember) ui.LeaveRequested?.Invoke(); }
        catch (Exception ex) { Debug.LogError("[Arcade] Leave callback: " + ex); }
        return false;
    }
    private static bool NativeMemberPrefix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui == null || !ui.Owns(__instance)) return true;
        if (__instance._ViewAPI != null) ui.RenderState(__instance._ViewAPI);
        return false;
    }
    private static bool ReturnPrefix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui == null || !ui.Owns(__instance)) return true;
        ui._custom = false;
        __instance.CloseUI();
        return false;
    }
    private static void RoomClosedPostfix(UITeamGamePlaySystem __instance)
    {
        var ui = _current;
        if (ui != null && ui._roomOwner == __instance.Pointer) { HideOtherRoomViews(); ui._custom = false; ui._roomOwner = IntPtr.Zero; ui._renderedView = IntPtr.Zero; }
    }
    private static bool NativeSelectionPrefix(UITeamGamePlaySystem __instance)
    {
        // Native initialization selects its first map; that must not revoke the custom room or issue native room actions.
        return _current == null || !_current.Owns(__instance);
    }

    public void Dispose()
    {
        if (_disposed) return;
        // Remove our listeners before releasing delegate roots; rebuilding restores original list indices.
        try
        {
            Hide();
            var avatarPointers = new HashSet<IntPtr>(_avatars.Values.Where(s => s != null).Select(s => s!.Pointer));
            foreach (var view in UnityEngine.Object.FindObjectsOfType<UI_TeamGamePlay_ViewAPI>(true))
                if (view.gameObject.scene.IsValid())
                    foreach (var image in view.GetComponentsInChildren<UnityEngine.UI.Image>(true))
                        if (image.sprite != null && avatarPointers.Contains(image.sprite.Pointer)) image.sprite = null;
            RestoreNativeCardScroll();
            if (_list != null && _originalCount >= 2 && _list.field_Private_List_1_UGUI_Variables_0?.Count >= _originalCount + 1)
            {
                _writingCard = true;
                _list.Set_CreateTeam_ListCount(_originalCount);
            }
        }
        catch (Exception ex) { Debug.LogError("[Arcade] UI cleanup: " + ex); }
        finally
        {
            _disposed = true;
            MelonLoader.MelonEvents.OnUpdate.Unsubscribe(TickCards);
            _custom = false;
            _harmony?.UnpatchSelf();
            _harmony = null;
            if (ReferenceEquals(_current, this)) _current = null;
            _callbacks.Clear();
            // Rebind original buttons via the unpatched native implementation.
            try
            {
                var system = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
                if (_list != null && system?._ViewAPI?.Ctrl?.Pointer == _list.Pointer) system.SetModels();
            }
            catch (Exception ex) { Debug.LogError("[Arcade] Original cards restore: " + ex); }
            _list = null;
            if (_fallbackRoot != null)
            {
                var system = SingletonMonoUI<UITeamGamePlaySystem>._Instance;
                if (system != null && system._ViewAPI != null && system._ViewAPI.gameObject.Pointer == _fallbackRoot.Pointer)
                    system._ViewAPI = null;
                _fallbackRoot.SetActive(false);
                UnityEngine.Object.Destroy(_fallbackRoot);
            }
            _fallbackRoot = null;
            _viewLoader?.Recycle();
            _viewLoader = null;
            _avatars.Clear();
            _avatarLoader?.Recycle();
            _avatarLoader = null;
            if (_cardSprite != null) UnityEngine.Object.Destroy(_cardSprite);
            if (_cardTexture != null) UnityEngine.Object.Destroy(_cardTexture);
            _cardSprite = null; _cardTexture = null;
            if (_doudizhuCardSprite != null) UnityEngine.Object.Destroy(_doudizhuCardSprite);
            if (_doudizhuCardTexture != null) UnityEngine.Object.Destroy(_doudizhuCardTexture);
            _doudizhuCardSprite = null; _doudizhuCardTexture = null;
        }
    }
}
