using Chat.Client;
using HarmonyLib;
using Il2Cpp;
using Il2CppInutan;
using MelonLoader;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;
using NativeList = Il2CppSystem.Collections.Generic.List<Il2CppInutan.UIChatSystem.EmotionData>;

namespace EmojiModule;

// Runs only on the Unity thread. Custom traffic never enters the game's chat transport.
internal sealed class NativeChatIntegration : IDisposable
{
    private const string Marker = "\u2063mod-emoji:";
    private const string LabelName = "EmojiModuleLabel";
    private const string OverlayName = "EmojiModuleChoice";
    private static NativeChatIntegration? _active;
    private readonly Func<IReadOnlyList<EmojiStore.Item>> _items;
    private readonly Action<string> _send;
    private readonly Func<string, Sprite?> _sprite;
    private readonly HarmonyLib.Harmony _harmony = new("mod.emoji.native-chat");
    private readonly Dictionary<IntPtr, Choice> _choices = new();
    private readonly List<EmojiEnvelope> _pending = new();
    private bool _disposed;
    private bool _refreshing;
    private sealed record Choice(string Hash, string Name, Callback<Il2CppSystem.Object> Callback, UIChatSystem.EmotionData Data);
    private sealed class CellState
    {
        public GameObject Cell = null!;
        public GameObject Overlay = null!;
        public Image Icon = null!;
        public Text Label = null!;
        public Button Button = null!;
        public readonly List<(Graphic Graphic, bool Enabled)> Graphics = new();
        public readonly List<(CanvasGroup Group, float Alpha, bool Blocks, bool Interactable, bool Owned)> Groups = new();
        public readonly List<CanvasGroup> OwnedGroups = new();
        public Action? Click; // Root the IL2CPP button delegate until the pooled cell is released.
        public void Restore()
        {
            if (Overlay != null) Overlay.SetActive(false);
            foreach (var state in Graphics) if (state.Graphic != null) state.Graphic.enabled = state.Enabled;
            foreach (var state in Groups) if (state.Group != null)
            { state.Group.alpha = state.Alpha; state.Group.blocksRaycasts = state.Blocks; state.Group.interactable = state.Interactable; }
            Graphics.Clear(); Groups.Clear(); Click = null;
            if (Button != null) Button.onClick.RemoveAllListeners();
        }
    }
    private readonly Dictionary<int, CellState> _cells = new();
    private readonly NativeEmojiBubble _bubbles = new();
    private EmojiScope _lastPublicScope = EmojiScope.Nearby;

    public EmojiScope CaptureSendScope()
    {
        var channel = UIChatSystem.Instance?._LastChatChannel;
        if (channel == eChatChannelType.Private) return EmojiScope.Private;
        if (channel.HasValue) TrackScope(channel.Value);
        return _lastPublicScope;
    }
    public EmojiDestination CaptureDestination()
    {
        var system = UIChatSystem.Instance;
        if (system?._LastChatChannel == eChatChannelType.Private)
            return system._PrivatePlayerID > 0
                ? new EmojiDestination(EmojiScope.Private, system._PrivatePlayerID, system._PrivatePlayerNickName ?? "")
                : new EmojiDestination(EmojiScope.Private, 0, "");
        return new EmojiDestination(CaptureSendScope(), 0, "");
    }
    private void TrackScope(eChatChannelType channel)
    {
        if (channel == eChatChannelType.Current) _lastPublicScope = EmojiScope.Nearby;
        else if (channel == eChatChannelType.Channel) _lastPublicScope = EmojiScope.World;
    }
    private static void ChannelChanged(eChatChannelType __0) => _active?.TrackScope(__0);

    public NativeChatIntegration(Func<IReadOnlyList<EmojiStore.Item>> items, Action<string> sendHash,
        Func<string, Sprite?> sprite)
    { _items = items; _send = sendHash; _sprite = sprite; }

    public void Start()
    {
        if (_active != null) throw new InvalidOperationException("Native emoji integration already started");
        _active = this;
        try
        {
            Patch(typeof(UIChatSystem), nameof(UIChatSystem.OnPanelReady), null, nameof(PanelReady));
            // OnEmote rebuilds the list through an inlined setter inside ShowExpressPage.
            Patch(typeof(UIChatSystem), nameof(UIChatSystem.ShowExpressPage), null, nameof(PanelReady));
            Patch(typeof(UIChatSystem), nameof(UIChatSystem.OnChangeChatChannel), null, nameof(ChannelChanged));
            // Preserve local emoji when an ordinary native contact selection reloads official history.
            Patch(typeof(ChatSystem), nameof(ChatSystem.GetPrivateChatMsgRecordRsp), nameof(CapturePrivateHistory), nameof(RestorePrivateHistory));
            Patch(typeof(UI_Chat_ViewCtrl), nameof(UI_Chat_ViewCtrl.SetEmotionListData), nameof(PrepareList), null);
            Patch(typeof(UI_Chat_ViewCtrl), nameof(UI_Chat_ViewCtrl.OnEmotionCellRender), nameof(RenderChoice), null);
            Patch(typeof(UI_Chat_ViewCtrl), nameof(UI_Chat_ViewCtrl.OnCellRender), null, nameof(RenderMessage));
            Refresh();
        }
        catch { _harmony.UnpatchSelf(); _bubbles.Dispose(); _active = null; throw; }
    }
    private void Patch(Type type, string name, string? prefix, string? postfix) => _harmony.Patch(
        AccessTools.Method(type, name) ?? throw new MissingMethodException(type.FullName, name),
        prefix == null ? null : new HarmonyMethod(typeof(NativeChatIntegration), prefix),
        postfix == null ? null : new HarmonyMethod(typeof(NativeChatIntegration), postfix));
    private static void Guard(Action action)
    {
        try { action(); } catch (Exception e) { MelonLogger.Warning("[Emoji/native] " + e.Message); }
    }
    private static void PanelReady() { if (_active is { } a) Guard(a.Refresh); }
    private static void PrepareList(NativeList __0) { if (_active is { } a) Guard(() => a.Extend(__0)); }
    private void Extend(NativeList list)
    {
        if (_disposed || list == null || UIChatSystem.Instance?._ExpressPageEmotionType == eEmotionType.Textemotion) return;
        // Retain a valid config for native list bookkeeping; custom cells bypass native icon rendering.
        // Reuse the same EmotionData objects across category refreshes so pointers and callbacks stay bounded.
        for (int i = list.Count - 1; i >= 0; i--)
            if (_choices.ContainsKey(list[i].Pointer)) list.RemoveAt(i);
        if (UIChatSystem.Instance?._ExpressPageEmotionType != eEmotionType.Default || list.Count == 0) return;
        // Only the default category contains custom entries; other native categories stay unchanged.
        var template = list[0].EmotionConfig;
        foreach (var item in _items().Take(128)) Add(item.Hash, item.Name);
        void Add(string hash, string name)
        {
            var cached = _choices.Values.FirstOrDefault(x => x.Hash == hash);
            if (cached != null)
            {
                _choices[cached.Data.Pointer] = cached with { Name = name };
                list.Add(cached.Data); return;
            }
            Callback<Il2CppSystem.Object> callback = new Action<Il2CppSystem.Object>(_ =>
                Guard(() =>
                {
                    if (_disposed) return;
                    _send(hash);
                }));
            var data = new UIChatSystem.EmotionData { EmotionConfig = template, Callback = callback };
            _choices[data.Pointer] = new Choice(hash, name, callback, data); // Root the native data and delegate.
            list.Add(data);
        }
    }
    public void Refresh()
    {
        if (_disposed || _refreshing) return;
        _refreshing = true;
        foreach (int key in _cells.Where(x => x.Value.Cell == null).Select(x => x.Key).ToArray())
            _cells.Remove(key);
        try
        {
            var system = UIChatSystem.Instance;
            var ctrl = system?._ViewAPI?.Ctrl;
            if (ctrl == null) return;
            var list = ctrl._ChatEmotionConfigures;
            if (system!._ExpressPageEmotionType != eEmotionType.Textemotion && list != null && list.Count != 0)
                ctrl.SetEmotionListData(list);
            foreach (var message in _pending.ToArray())
                if (TryAppend(message)) _pending.Remove(message);
        }
        finally { _refreshing = false; }
    }
    // Prefix: custom entries must not start the native template's asynchronous icon load.
    private static bool RenderChoice(UI_Chat_ViewCtrl __instance, Transform __0, int __1)
    {
        var a = _active;
        if (a == null) return true;
        var list = __instance._ChatEmotionConfigures;
        if (list == null || __1 < 0 || __1 >= list.Count) return true;
        bool custom = a._choices.TryGetValue(list[__1].Pointer, out var choice);
        Guard(() =>
        {
            // The callback already supplies the list-owned cell root. GetItemGameObject is
            // a pool/factory operation, not a lookup: calling it here can add another native prefab.
            var cell = __0 == null ? null : __0.gameObject;
            if (cell == null) return;
            int key = cell.GetInstanceID();
            if (a._cells.TryGetValue(key, out var state))
            {
                state.Restore();
                if (state.Cell != cell || state.Overlay == null)
                { a._cells.Remove(key); state = null; }
            }
            if (!custom) return; // Restore BEFORE the normal renderer assigns its sprite and callback.
            state ??= a.CreateCell(cell);
            a._cells[key] = state;
            a.BindCell(state, choice!);
        });
        // Fail closed on custom-render errors: never fall through and display/send the template.
        return !custom;
    }
    private CellState CreateCell(GameObject cell)
    {
        var state = new CellState { Cell = cell };
        var go = new GameObject(OverlayName);
        go.SetActive(false);
        try
        {
        var rect = go.AddComponent<RectTransform>();
        rect.SetParent(cell.transform, false);
        rect.anchorMin = Vector2.zero; rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero; rect.offsetMax = Vector2.zero;
        go.AddComponent<RectMask2D>();
        var hit = go.AddComponent<Image>();
        hit.color = Color.white; hit.raycastTarget = true;
        state.Button = go.AddComponent<Button>(); state.Button.targetGraphic = hit;
        state.Button.transition = Selectable.Transition.None;
        var navigation = state.Button.navigation; navigation.mode = Navigation.Mode.None; state.Button.navigation = navigation;
        var iconGo = new GameObject("Icon");
        var iconRect = iconGo.AddComponent<RectTransform>(); iconRect.SetParent(rect, false);
        iconRect.anchorMin = Vector2.zero; iconRect.anchorMax = Vector2.one;
        iconRect.offsetMin = new Vector2(6, 26); iconRect.offsetMax = new Vector2(-6, -6);
        state.Icon = iconGo.AddComponent<Image>(); state.Icon.preserveAspect = true; state.Icon.raycastTarget = false;
        var labelGo = new GameObject(LabelName);
        var labelRect = labelGo.AddComponent<RectTransform>(); labelRect.SetParent(rect, false);
        labelRect.anchorMin = Vector2.zero; labelRect.anchorMax = new Vector2(1, 0);
        labelRect.offsetMin = new Vector2(3, 2); labelRect.offsetMax = new Vector2(-3, 24);
        state.Label = labelGo.AddComponent<Text>();
        try { state.Label.font = Resources.GetBuiltinResource<Font>("Arial.ttf"); }
        catch { state.Label.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }
        state.Label.fontSize = 14; state.Label.alignment = TextAnchor.MiddleCenter;
        state.Label.horizontalOverflow = HorizontalWrapMode.Wrap; state.Label.verticalOverflow = VerticalWrapMode.Truncate;
        state.Label.color = Color.black; state.Label.raycastTarget = false;
        state.Overlay = go;
        return state;
        }
        catch { Object.Destroy(go); throw; }
    }
    private void BindCell(CellState state, Choice choice)
    {
        // Mask the original visual subtree without changing its sprite, dimensions or click listeners.
        // CanvasGroup also hides a late callback from a previous native bind of this pooled cell.
        foreach (var graphic in state.Cell.GetComponentsInChildren<Graphic>(true))
        {
            if (graphic.transform.IsChildOf(state.Overlay.transform)) continue;
            state.Graphics.Add((graphic, graphic.enabled)); graphic.enabled = false;
        }
        for (int i = 0; i < state.Cell.transform.childCount; i++)
        {
            var child = state.Cell.transform.GetChild(i);
            if (child == state.Overlay.transform) continue;
            var group = child.GetComponent<CanvasGroup>();
            bool owned = group == null;
            if (owned) { group = child.gameObject.AddComponent<CanvasGroup>(); state.OwnedGroups.Add(group); }
            state.Groups.Add((group!, group!.alpha, group.blocksRaycasts, group.interactable, owned));
            group.alpha = 0; group.blocksRaycasts = false; group.interactable = false;
        }
        state.Icon.sprite = choice.Hash.Length == 0 ? null : _sprite(choice.Hash);
        state.Icon.enabled = state.Icon.sprite != null;
        state.Label.text = choice.Name.Length > 12 ? choice.Name[..12] : choice.Name;
        state.Click = () => Guard(() =>
        {
            if (_disposed) return;
            _send(choice.Hash);
        });
        state.Button.onClick.AddListener(state.Click);
        state.Overlay.transform.SetAsLastSibling(); state.Overlay.SetActive(true);
    }
    public void Append(EmojiEnvelope message)
    {
        if (_disposed) return;
        if (message.Scope != EmojiScope.Private && _sprite(message.Hash) is { } sprite)
            Guard(() => _bubbles.Show(message, sprite));
        if (!TryAppend(message)) { if (_pending.Count >= 100) _pending.RemoveAt(0); _pending.Add(message); }
    }
    private bool TryAppend(EmojiEnvelope message)
    {
        var system = UIChatSystem.Instance;
        var model = system?.ChatModel;
        if (model == null || _sprite(message.Hash) == null) return false;
        var configs = Il2CppProtocol.ChatConfigureManager.ChatEmotion;
        if (configs == null || configs.Length == 0) return false;
        var identity = NativeEmojiIdentity.Resolve(message.From, model);
        // Route by the sender's captured scope, never the receiver's current tab.
        PrivateData? privateData = null;
        var channel = message.Scope == EmojiScope.Private ? eChatChannelType.Private
            : message.Scope == EmojiScope.World ? eChatChannelType.Channel : eChatChannelType.Current;
        Il2CppSystem.Collections.Generic.List<ChatMessageData> messages;
        if (message.Scope == EmojiScope.Private)
        {
            privateData = ResolvePrivate(system!, model, message, ref identity);
            if (privateData == null) return false; // Retry when local identity/contact data becomes available.
            messages = privateData.ChatMessageDatas;
        }
        else
        {
            if (model.ChatMessages == null) return false;
            if (!model.ChatMessages.ContainsKey(channel))
                model.ChatMessages.Add(channel, new Il2CppSystem.Collections.Generic.List<ChatMessageData>());
            messages = model.ChatMessages[channel];
        }
        var data = new ChatMessageData
        {
            PlayerID = identity.PlayerId,
            PlayerHead = identity.Head,
            AvatarFrame = identity.Frame,
            TitleID = identity.Title,
            PlayerNickName = message.From,
            Message = Marker + message.Hash,
            EmoteID = configs[0].ID, // Valid native placeholder until our renderer supplies the sprite.
            ChatChannelType = channel,
            ChatPositionType = identity.Self ? UI_Chat_Define.eChatType.MessageRight : UI_Chat_Define.eChatType.MessageLeft,
            ChatMessageType = UI_Chat_Define.eMessageType.Expression,
            TextHeight = 128,
            OldTime = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            Time = Il2CppSystem.DateTime.Now
        };
        messages.Add(data);
        TrimMarkers(messages);
        if (privateData != null)
        {
            bool selected = IsSelectedPrivate(system!, privateData.PrivatePlayerID);
            // Preserve other contacts' unread counts and never switch the current conversation.
            if (selected) privateData.NewMessageCount = 0;
            else if (!identity.Self && privateData.NewMessageCount < int.MaxValue) privateData.NewMessageCount++;
            Guard(() => RefreshPrivates(system!, model));
            if (selected) Guard(() => system!.UpdateChatMessage(messages));
        }
        else if (system!._LastChatChannel == channel) system.UpdateChatMessage(messages);
        Guard(() => PublishPreview(data, message.Name));
        return true;
    }
    private static PrivateData? ResolvePrivate(UIChatSystem system, ChatModel model, EmojiEnvelope message,
        ref NativeEmojiIdentity identity)
    {
        var privates = model.PrivateChatDatas;
        if (privates == null) return null;
        long peerId;
        if (identity.Self)
        {
            peerId = message.PeerId; // Captured locally before sending; never an inbound wire identity.
            if (peerId <= 0 || identity.PlayerId <= 0 || peerId == identity.PlayerId) return null;
        }
        else
        {
            long matched = 0;
            foreach (var entry in privates)
            {
                var contact = entry.Value;
                if (contact == null || entry.Key <= 0 || contact.PrivatePlayerID != entry.Key
                    || !string.Equals(contact.PlayerNickName, message.From, StringComparison.OrdinalIgnoreCase)) continue;
                if (matched != 0 && matched != entry.Key) return null;
                matched = entry.Key;
            }
            if (matched > 0 && identity.PlayerId > 0 && matched != identity.PlayerId) return null;
            peerId = identity.PlayerId > 0 ? identity.PlayerId : matched;
            if (peerId <= 0) return null;
        }
        PrivateData? data = privates.ContainsKey(peerId) ? privates[peerId] : null;
        if (data != null && data.PrivatePlayerID != peerId) return null;
        if (data == null)
        {
            var profile = IPlayerSystem.GetOtherPlayerDataByID(peerId); // Local cache only.
            string nick = identity.Self ? profile?.NickName ?? "" : message.From;
            if (identity.Self && system._PrivatePlayerID == peerId && !string.IsNullOrWhiteSpace(system._PrivatePlayerNickName))
                nick = system._PrivatePlayerNickName;
            if (string.IsNullOrWhiteSpace(nick)) return null;
            data = new PrivateData
            {
                PrivatePlayerID = peerId, PlayerNickName = nick,
                PlayerHead = identity.Self ? profile?.Head ?? (system._PrivatePlayerID == peerId ? system._PrivatePlayerHeadID : 0) : identity.Head,
                AvatarFrame = identity.Self ? profile?.AvatarFrame ?? 0 : identity.Frame,
                ChatMessageDatas = new Il2CppSystem.Collections.Generic.List<ChatMessageData>(),
                NewMessageCount = 0, IsNewPrivater = !identity.Self
            };
            privates.Add(peerId, data);
        }
        data.ChatMessageDatas ??= new Il2CppSystem.Collections.Generic.List<ChatMessageData>();
        if (!identity.Self)
        {
            // Private-only contacts need not appear in scene entities or public history.
            identity = identity with { PlayerId = peerId,
                Head = identity.Head > 0 ? identity.Head : data.PlayerHead,
                Frame = identity.PlayerId > 0 ? identity.Frame : data.AvatarFrame };
            data.PlayerHead = identity.Head;
            data.AvatarFrame = identity.Frame;
        }
        return data;
    }
    private static bool IsSelectedPrivate(UIChatSystem system, long peerId) =>
        system._LastChatChannel == eChatChannelType.Private && system._PrivatePlayerID == peerId
        && system._ViewAPI?.Ctrl?.gameObject.activeInHierarchy == true;

    private static void RefreshPrivates(UIChatSystem system, ChatModel model)
    {
        // Native GetPrivates(false) rebuilds contacts without selecting one. SetPrivate sends a
        // GetPrivateChatMsgRecord network request, so never call it (nor GetPrivates(true)) here.
        if (system._LastChatChannel == eChatChannelType.Private && system._ViewAPI?.Ctrl?.gameObject.activeInHierarchy == true)
        {
            system.GetPrivates(false);
            var contacts = system._ViewAPI.Ctrl._ChatPrivates;
            if (contacts != null)
                for (int i = 0; i < contacts.Count; i++)
                    if (contacts[i].PrivatePlayerID == system._PrivatePlayerID)
                    { system._ViewAPI.Ctrl.Set_PrivateList_Select(i); break; }
        }
        bool unread = false;
        if (model.PrivateChatDatas != null)
            foreach (var entry in model.PrivateChatDatas)
                if (entry.Value != null && entry.Value.NewMessageCount > 0) { unread = true; break; }
        system._isNewPrivateMessage = unread;
        system._ViewAPI?.Set_ChatPrivate_Redpoint(unread);
    }
    private static void CapturePrivateHistory(long __1, out List<ChatMessageData>? __state)
    {
        List<ChatMessageData>? snapshot = null;
        Guard(() =>
        {
            if (_active is not { _disposed: false } || __1 <= 0) return;
            var privates = UIChatSystem.Instance?.ChatModel?.PrivateChatDatas;
            if (privates == null || !privates.ContainsKey(__1)) return;
            var messages = privates[__1]?.ChatMessageDatas;
            if (messages == null) return;
            snapshot = new List<ChatMessageData>();
            for (int i = 0; i < messages.Count; i++)
                if (messages[i].Message?.StartsWith(Marker, StringComparison.Ordinal) == true) snapshot.Add(messages[i]);
        });
        __state = snapshot;
    }
    private static void RestorePrivateHistory(long __1, PrivateData __result, List<ChatMessageData>? __state)
    {
        Guard(() =>
        {
            if (_active is not { _disposed: false } || __result == null || __1 <= 0
                || __result.PrivatePlayerID != __1 || __state == null) return;
            var system = UIChatSystem.Instance;
            var model = system?.ChatModel;
            if (model?.PrivateChatDatas == null) return;
            // The postfix runs inside the normal native response, never initiates a request.
            // Pointer identity keeps repeated sends of the same image as independent messages.
            var messages = __result.ChatMessageDatas
                ?? new Il2CppSystem.Collections.Generic.List<ChatMessageData>();
            var pointers = new HashSet<IntPtr>();
            for (int i = 0; i < messages.Count; i++) pointers.Add(messages[i].Pointer);
            foreach (var message in __state)
                if (pointers.Add(message.Pointer)) messages.Add(message);
            TrimMarkers(messages);
            __result.ChatMessageDatas = messages;
            if (IsSelectedPrivate(system!, __1)) system!.UpdateChatMessage(messages);
        });
    }
    private static void TrimMarkers(Il2CppSystem.Collections.Generic.List<ChatMessageData> messages)
    {
        int count = 0;
        for (int i = messages.Count - 1; i >= 0; i--)
            if (messages[i].Message?.StartsWith(Marker, StringComparison.Ordinal) == true && ++count > 100) messages.RemoveAt(i);
    }
    private static void PublishPreview(ChatMessageData source, string name)
    {
        // Keep the full-history marker/expression untouched. The collapsed HUD needs readable text.
        var preview = new ChatMessageData
        {
            PlayerID = source.PlayerID, PlayerHead = source.PlayerHead,
            PlayerNickName = source.PlayerNickName, AvatarFrame = source.AvatarFrame, TitleID = source.TitleID,
            ChatChannelType = source.ChatChannelType, ChatPositionType = source.ChatPositionType,
            ChatMessageType = UI_Chat_Define.eMessageType.Text,
            Message = "[" + name + "]", IsTranslateSuccess = false,
            OldTime = source.OldTime, Time = source.Time
        };
        UIEventManager.SendEvent<UIMainSystem>(UIEventID.OnUpdateChatDataContent, new ChatMessageDataUIEvent { Data = preview });
    }
    private static void RenderMessage(UI_Chat_ViewCtrl __instance, Transform __0, int __1)
    {
        if (_active is { } a) Guard(() =>
        {
            var list = __instance._ChatDatas;
            if (list == null || __1 < 0 || __1 >= list.Count) return;
            string message = list[__1].Message ?? "";
            if (!message.StartsWith(Marker, StringComparison.Ordinal)) return;
            var sprite = a._sprite(message[Marker.Length..]);
            if (sprite == null) return;
            // Inspect the rendered hierarchy; never acquire another item from the native list.
            var item = __0 == null ? null : __0.GetComponentInChildren<UI_Chat_ViewSub_Item>(true);
            if (item == null) return;
            item.SetMessageType(UI_Chat_Define.eMessageType.Expression);
            item.SetMessageExpression(sprite);
        });
    }
    public void Reset(bool includePrivate = true)
    {
        if (includePrivate) _pending.Clear();
        else _pending.RemoveAll(message => message.Scope != EmojiScope.Private);
        var system = UIChatSystem.Instance;
        var model = system?.ChatModel;
        if (model == null) return;
        var chats = model.ChatMessages;
        if (chats != null)
            foreach (var channel in new[] { eChatChannelType.Current, eChatChannelType.Channel })
            {
                if (!chats.ContainsKey(channel)) continue;
                var list = chats[channel];
                bool changed = RemoveMarkers(list);
                if (changed && system!._LastChatChannel == channel) system.UpdateChatMessage(list);
            }
        if (!includePrivate || model.PrivateChatDatas == null) return;
        bool privateChanged = false;
        foreach (var entry in model.PrivateChatDatas)
        {
            var list = entry.Value?.ChatMessageDatas;
            if (list == null || !RemoveMarkers(list)) continue;
            privateChanged = true;
            if (IsSelectedPrivate(system!, entry.Key)) Guard(() => system!.UpdateChatMessage(list));
        }
        if (privateChanged) Guard(() => RefreshPrivates(system!, model));
    }
    private static bool RemoveMarkers(Il2CppSystem.Collections.Generic.List<ChatMessageData> list)
    {
        bool changed = false;
        for (int i = list.Count - 1; i >= 0; i--)
            if (list[i].Message?.StartsWith(Marker, StringComparison.Ordinal) == true)
            { list.RemoveAt(i); changed = true; }
        return changed;
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _bubbles.Dispose();
        Guard(() => Reset());
        _harmony.UnpatchSelf();
        if (ReferenceEquals(_active, this)) _active = null;
        foreach (var state in _cells.Values) Guard(() =>
        {
            state.Restore();
            if (state.Overlay != null) Object.Destroy(state.Overlay);
            foreach (var group in state.OwnedGroups) if (group != null) Object.Destroy(group);
        });
        _cells.Clear();
        Guard(() =>
        {
            var system = UIChatSystem.Instance;
            var ctrl = system?._ViewAPI?.Ctrl;
            var all = system?._Emotions;
            if (all != null)
                for (int i = all.Count - 1; i >= 0; i--) if (_choices.ContainsKey(all[i].Pointer)) all.RemoveAt(i);
            var list = ctrl?._ChatEmotionConfigures;
            if (list == null) return;
            bool changed = false;
            for (int i = list.Count - 1; i >= 0; i--)
                if (_choices.ContainsKey(list[i].Pointer)) { list.RemoveAt(i); changed = true; }
            if (changed && system!._ExpressPageEmotionType != eEmotionType.Textemotion) ctrl!.SetEmotionListData(list);
            foreach (var text in ctrl!.GetComponentsInChildren<Text>(true))
                if (text.gameObject.name == LabelName) Object.Destroy(text.gameObject);
        });
        _choices.Clear();
    }
}
