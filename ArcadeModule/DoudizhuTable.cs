using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace ArcadeModule;

/// <summary>
/// IMGUI table for the server-authoritative Dou Dizhu game.
/// It only renders state and sends user intents; card legality remains on the server.
/// </summary>
internal sealed class DoudizhuTable : IDisposable
{
    private const float DesignWidth = 1280f;
    private const float DesignHeight = 720f;

    private static readonly string[] RankNames =
    {
        "", "", "", "3", "4", "5", "6", "7", "8", "9", "10", "J", "Q", "K", "A", "2"
    };

    private JObject? _state;
    private string _selfId = "";
    private readonly HashSet<int> _selected = new();
    private readonly Dictionary<string, List<int>> _seatPlays = new();
    private readonly DoudizhuAvatars _avatars = new();
    private bool _visible;
    private bool _minimized;
    private bool _disposed;
    private string _notice = "";
    private JObject? _wallet;

    // The server timestamp is sampled when Apply arrives. This keeps countdowns stable
    // without assuming that serverNowMs and the local wall clock use the same epoch.
    private long _serverNowMs;
    private float _serverSampleRealtime;

    private Texture2D? _pixel;
    private Texture2D? _panelTexture;
    private Texture2D? _panelLightTexture;
    private Texture2D? _accentTexture;
    private Texture2D? _goldTexture;
    private Texture2D? _mutedTexture;
    private Texture2D? _dangerTexture;
    private Texture2D? _cardTexture;
    private Texture2D? _cardSelectedTexture;
    private Texture2D? _feltTexture;
    private readonly Texture2D?[] _suitTextures = new Texture2D?[4];
    private Texture2D? _shadowTexture;
    private Texture2D? _crownTexture;
    private readonly Dictionary<(int, Color, FontStyle, TextAnchor), GUIStyle> _labels = new();
    private readonly Dictionary<Texture2D, GUIStyle> _boxes = new();
    private readonly Dictionary<(Texture2D, int), GUIStyle> _buttons = new();
    private static readonly Color Cream = new(.97f, .94f, .83f);
    private static readonly Color Gold = new(1f, .79f, .37f);
    private static readonly Color Dim = new(.56f, .70f, .69f);
    private static readonly Rect TableBounds = new(22, 18, 1236, 684);
    private static readonly Rect MiniBounds = new(1050, 12, 208, 46);

    public bool Visible => _visible && !_disposed;
    public bool Expanded => Visible && !_minimized;

    public void SetWallet(JObject wallet) => _wallet = (JObject)wallet.DeepClone();

    public void Open()
    {
        if (_disposed) return;
        if (_state != null && IsDoudizhuPhase(_state)) _visible = true;
        _minimized = false;
    }

    public void Apply(JObject? state, string selfId)
    {
        if (_disposed) return;
        bool sameMatch = _state != null && state != null && ReadString(_state["matchId"]) == ReadString(state["matchId"]) && _selfId == selfId;
        long estimatedNow = _serverNowMs + (long)((Time.realtimeSinceStartup - _serverSampleRealtime) * 1000f);
        if (!sameMatch) _selected.Clear();
        _selfId = selfId ?? "";
        _avatars.SelfId = _selfId;
        UpdateSeatPlays(state);
        _state = state == null ? null : (JObject)state.DeepClone();
        _selected.RemoveWhere(id => !HandCards().Contains(id));

        if (_state == null)
        {
            _visible = false;
            return;
        }

        _serverNowMs = ReadLong(_state["serverNowMs"], 0);
        if (sameMatch) _serverNowMs = Math.Max(_serverNowMs, estimatedNow);
        _serverSampleRealtime = Time.realtimeSinceStartup;
        _visible = IsDoudizhuPhase(_state);
    }

    public void SetNotice(string msg)
    {
        if (_disposed) return;
        _notice = LocalizeNotice(msg ?? "");
    }

    public void Clear()
    {
        _state = null;
        _selfId = "";
        _selected.Clear();
        _seatPlays.Clear();
        _notice = "";
        _visible = false;
        _minimized = false;
        _serverNowMs = 0;
        _serverSampleRealtime = 0;
    }

    public void Draw(bool busy, Action<string, JObject?> send, Action leave)
    {
        if (_disposed || !_visible || _state == null) return;
        if (send == null) throw new ArgumentNullException(nameof(send));
        if (leave == null) throw new ArgumentNullException(nameof(leave));

        EnsureTextures();
        Matrix4x4 oldMatrix = GUI.matrix;
        Color oldColor = GUI.color;
        Color oldContentColor = GUI.contentColor;
        Color oldBackgroundColor = GUI.backgroundColor;
        bool oldEnabled = GUI.enabled;

        float scale = Mathf.Min(Screen.width / DesignWidth, Screen.height / DesignHeight);
        float ox = (Screen.width - DesignWidth * scale) * .5f;
        float oy = (Screen.height - DesignHeight * scale) * .5f;
        GUI.matrix = Matrix4x4.TRS(new Vector3(ox, oy, 0), Quaternion.identity, new Vector3(scale, scale, 1));

        try
        {
            // Other mods share IMGUI globals. Never inherit their tint/disabled state.
            GUI.color = GUI.contentColor = GUI.backgroundColor = Color.white;
            GUI.enabled = true;
            if (_minimized)
            {
                DrawMinimized();
                ConsumePointer(MiniBounds);
                return;
            }

            DrawTable(busy, send, leave);
            ConsumePointer(TableBounds);
        }
        finally
        {
            GUI.enabled = oldEnabled;
            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
            GUI.contentColor = oldContentColor;
            GUI.backgroundColor = oldBackgroundColor;
        }
    }

    private void DrawTable(bool busy, Action<string, JObject?> send, Action leave)
    {
        Panel(TableBounds, _panelTexture!);
        GUI.DrawTexture(new Rect(52, 107, 1176, 1), _mutedTexture!);
        GUI.DrawTexture(new Rect(44, 115, 1192, 385), _feltTexture!);
        Panel(new Rect(44, 508, 1192, 166), _panelLightTexture!);
        GUI.Label(new Rect(62, 38, 190, 37), "斗地主", Label(29, Cream, FontStyle.Bold));
        GUI.Label(new Rect(64, 78, 320, 20), "三人牌局  /  " + PhaseCaption(), Label(12, Dim, FontStyle.Normal));
        DrawBottomCards();

        GUI.enabled = true;
        if (GUI.Button(ActionRect("minimize"), "收起", SmallButton())) _minimized = true;
        if (GUI.Button(ActionRect("leave"), "退出", DangerButton()))
        {
            _visible = false;
            leave();
        }
        GUI.enabled = true;

        DrawPlayers();
        DrawCenterBoard();
        DrawHand(busy);
        DrawActions(busy, send, leave);
        GUI.enabled = true;
        GUI.Label(new Rect(64, 671, 280, 24), "当前倍率 ×" + ReadLong(_state?["ddz"]?["multiplier"], 1),
            Label(16, Gold, FontStyle.Bold));
        string footer = _notice.Length > 0 ? _notice : busy ? "正在同步，请稍候…" : "";
        if (footer.Length > 0)
            GUI.Label(new Rect(360, 677, 838, 20), footer,
                Label(12, _notice.Length > 0 ? new Color(1f, .65f, .45f) : Dim, FontStyle.Normal, TextAnchor.MiddleCenter));
    }

    private void DrawMinimized()
    {
        Panel(MiniBounds, _panelTexture!);
        GUI.Label(new Rect(1064, 17, 88, 35), "斗地主", Label(16, Cream, FontStyle.Bold));
        GUI.enabled = true;
        if (GUI.Button(ActionRect("reopen"), "返回牌桌", SmallButton())) _minimized = false;
    }

    private static string Beans(long value) => value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    private bool WalletUnavailable => _wallet == null || ReadString(_wallet["error"]).Length > 0;
    private string WalletBalanceText => WalletUnavailable ? "金币暂不可用" : "金币  " + Beans(ReadLong(_wallet?["balance"], 0));
    private long? SeatBalance(JObject player)
    {
        if (ReadString(player["id"]) == _selfId)
            return WalletUnavailable ? null : ReadLong(_wallet?["balance"], 0);
        return player["beans"]?.Type == JTokenType.Integer && ReadLong(player["beans"], -1) >= 0
            ? ReadLong(player["beans"], -1) : null;
    }
    private string SeatBalanceText(JObject player) => ReadString(player["id"]) == _selfId
        ? WalletBalanceText : SeatBalance(player) is long balance ? "金币  " + Beans(balance) : "金币  --";

    private JObject? CurrentSettlement => _wallet?["lastSettlement"] is JObject settlement &&
        ReadString(settlement["matchId"]) == ReadString(_state?["matchId"]) ? settlement : null;
    private string SettlementText()
    {
        if (Phase() == "cancelled") return "本局取消，不扣金币";
        if (WalletUnavailable) return "金币暂未结算，请稍后重试";
        var result = CurrentSettlement;
        if (result == null) return "本局未计入金币";
        long delta = ReadLong(result["delta"], 0);
        return "本局金币  " + (delta > 0 ? "+" : "") + Beans(delta);
    }

    private void DrawPlayers()
    {
        var players = (_state?["players"] as JArray)?.OfType<JObject>().Take(3).ToArray() ?? Array.Empty<JObject>();
        int self = Array.FindIndex(players, p => ReadString(p["id"]) == _selfId);
        if (self < 0) return;
        DrawSeat(players[self], new Rect(58, 534, 124, 125), true, "你");
        if (players.Length > 1) DrawSeat(players[(self + 1) % players.Length], new Rect(1066, 170, 150, 200), false, "下家");
        if (players.Length > 2) DrawSeat(players[(self + 2) % players.Length], new Rect(64, 170, 150, 200), false, "上家");
    }

    private void DrawSeat(JObject player, Rect rect, bool self, string seat)
    {
        string id = ReadString(player["id"]);
        string landlord = ReadString(_state?["ddz"]?["landlordId"]);
        bool active = id == ReadString(_state?["ddz"]?["turnId"]);
        bool lord = id == landlord;
        Panel(rect, active ? _goldTexture! : _mutedTexture!);
        Panel(new Rect(rect.x + 2, rect.y + 2, rect.width - 4, rect.height - 4), _panelTexture!);
        float cx = rect.x + rect.width * .5f;
        float avatarY = rect.y + (self ? 10 : 14);
        var avatar = new Rect(cx - 25, avatarY, 50, 44);
        Panel(avatar, _accentTexture!);
        if (!DoudizhuAvatars.Draw(avatar, _avatars.Get(player)))
            GUI.Label(avatar, "玩家", Label(14, Cream, FontStyle.Bold, TextAnchor.MiddleCenter));
        if (lord) GUI.DrawTexture(new Rect(cx + 10, avatarY - 13, 30, 26), _crownTexture!);
        string nick = ReadString(player["nick"]);
        if (nick.Length == 0) nick = "玩家";
        if (nick.Length > 8) nick = nick.Substring(0, 7) + "…";
        GUI.Label(new Rect(rect.x + 4, avatarY + 46, rect.width - 8, 21), SeatBalanceText(player),
            Label(self ? 12 : 13, Gold, FontStyle.Bold, TextAnchor.MiddleCenter));
        GUI.Label(new Rect(rect.x + 6, avatarY + 68, rect.width - 12, 23), nick,
            Label(self ? 14 : 17, Cream, FontStyle.Bold, TextAnchor.MiddleCenter));
        string role = landlord.Length == 0 ? "待定身份" : lord ? "地主" : "农民";
        GUI.Label(new Rect(rect.x + 4, avatarY + 94, rect.width - 8, 18), seat + " · " + role,
            Label(11, lord ? Gold : Dim, FontStyle.Normal, TextAnchor.MiddleCenter));
        if (!self)
        {
            int count = ReadInt(player["cardCount"], 0);
            GUI.Label(new Rect(rect.x + 4, rect.y + 133, rect.width - 8, 30), count + " 张",
                Label(24, count <= 2 ? Gold : Cream, FontStyle.Bold, TextAnchor.MiddleCenter));
            GUI.Label(new Rect(rect.x + 2, rect.y + 168, rect.width - 4, 22), active ? "正在行动" : BidCaption(id),
                Label(12, active ? Gold : Dim, FontStyle.Bold, TextAnchor.MiddleCenter));
        }
    }

    private string BidCaption(string id)
    {
        if (Phase() != "bidding") return "等待出牌";
        var value = (_state?["ddz"]?["bids"] as JArray)?.OfType<JObject>().LastOrDefault(b => ReadString(b["id"]) == id)?["value"];
        return value == null ? "等待叫分" : ReadInt(value, 0) == 0 ? "不叫" : ReadInt(value, 0) + " 分";
    }

    private void DrawBottomCards()
    {
        var bottom = Cards(_state?["ddz"]?["bottom"]);
        GUI.Label(new Rect(493, 44, 53, 46), "底牌", Label(13, Dim, FontStyle.Bold, TextAnchor.MiddleCenter));
        for (int i = 0; i < 3; i++)
        {
            var r = new Rect(555 + i * 52, 32, 44, 62);
            if (i < bottom.Count) DrawCard(r, bottom[i], false);
            else
            {
                Panel(r, _mutedTexture!);
                Panel(new Rect(r.x + 3, r.y + 3, r.width - 6, r.height - 6), _accentTexture!);
                GUI.Label(r, "?", Label(22, Dim, FontStyle.Bold, TextAnchor.MiddleCenter));
            }
        }
        long cap = ReadLong(_state?["ddz"]?["settlementCap"], 0);
        GUI.Label(new Rect(725, 66, 325, 24), cap > 0 ? "单人输赢上限  " + Beans(cap) + " 金币" : "开局按三人最低余额封顶",
            Label(12, Dim, FontStyle.Normal));
    }

    private void DrawCenterBoard()
    {
        string phase = Phase();
        GUI.Label(new Rect(500, 244, 280, 38), "斗地主", Label(30, new Color(.26f, .49f, .43f), FontStyle.Bold, TextAnchor.MiddleCenter));
        if (phase == "finished" || phase == "cancelled")
        {
            GUI.Label(new Rect(280, 213, 720, 48), phase == "cancelled" ? "牌局已取消" : WinnerText(),
                Label(32, Gold, FontStyle.Bold, TextAnchor.MiddleCenter));
            GUI.Label(new Rect(280, 268, 720, 30), SettlementText(),
                Label(15, Cream, FontStyle.Normal, TextAnchor.MiddleCenter));
            long refill = phase == "finished" ? ReadLong(CurrentSettlement?["refill"], 0) : 0;
            if (phase == "cancelled" || refill > 0)
                GUI.Label(new Rect(280, 303, 720, 26), phase == "cancelled" ? LocalizeNotice(ReadString(_state?["ddz"]?["reason"]))
                    : "已自动补给 " + Beans(refill) + " 金币，继续玩吧！",
                    Label(14, Dim, FontStyle.Normal, TextAnchor.MiddleCenter));
        }
        else if (_seatPlays.Count == 0)
        {
            GUI.Label(new Rect(280, 292, 720, 35), phase == "bidding" ? "叫分抢地主" : "等待首家出牌",
                Label(22, Cream, FontStyle.Bold, TextAnchor.MiddleCenter));
        }
        else
        {
            foreach (var play in _seatPlays)
            {
                Rect area = PlayArea(play.Key);
                var caption = play.Key == _selfId ? new Rect(560, 330, 160, 23) : new Rect(area.x, area.y - 24, area.width, 23);
                GUI.Label(caption, play.Key == _selfId ? "你的出牌" : ShortName(PlayerName(play.Key)) + " 的出牌",
                    Label(12, Cream, FontStyle.Bold, PlayAnchor(play.Key)));
                var rects = PlayedCardRects(play.Key, play.Value.Count);
                for (int i = 0; i < play.Value.Count; i++) DrawCard(rects[i], play.Value[i], false);
            }
        }
        if (phase == "bidding" || phase == "playing")
        {
            bool mine = MyTurn();
            Panel(new Rect(475, 142, 330, 48), _panelTexture!);
            GUI.Label(new Rect(491, 146, 238, 40), mine ? phase == "bidding" ? "轮到你叫分" : "轮到你出牌" : "等待 " + ShortName(PlayerName(ReadString(_state?["ddz"]?["turnId"]))),
                Label(17, mine ? Gold : Cream, FontStyle.Bold, TextAnchor.MiddleCenter));
            GUI.Label(new Rect(731, 144, 60, 44), Mathf.Max(0, Mathf.CeilToInt(RemainingMs() / 1000f)).ToString(),
                Label(27, CountdownColor(), FontStyle.Bold, TextAnchor.MiddleCenter));
        }
    }

    private static string ShortName(string nick) => nick.Length > 7 ? nick.Substring(0, 6) + "…" : nick;

    // Cache only public plays actually observed in ordered authoritative snapshots.
    // Missing revisions may include a whole trick: discard history rather than invent it.
    private void UpdateSeatPlays(JObject? next)
    {
        string phase = ReadString(next?["phase"]);
        bool sameMatch = next != null && _state != null && ReadString(next["matchId"]) == ReadString(_state["matchId"]);
        if (!sameMatch || phase is not ("playing" or "finished") ||
            ReadLong(next?["version"], 0) > ReadLong(_state?["version"], 0) + 1)
            _seatPlays.Clear();
        var cards = Cards(next?["ddz"]?["lastCards"]);
        if (cards.Count == 0) { _seatPlays.Clear(); return; }
        string last = ReadString(next?["ddz"]?["lastPlayerId"]);
        string turn = ReadString(next?["ddz"]?["turnId"]);
        if (phase == "playing" && turn != last) _seatPlays.Remove(turn);
        if (last.Length > 0) _seatPlays[last] = cards.OrderByDescending(CardSortKey).ToList();
    }

    private TextAnchor PlayAnchor(string id) => id == _selfId ? TextAnchor.MiddleCenter : PlayArea(id).x > 640 ? TextAnchor.MiddleRight : TextAnchor.MiddleLeft;
    private Rect PlayArea(string id)
    {
        if (id == _selfId) return new Rect(426, 354, 428, 62);
        var players = (_state?["players"] as JArray)?.OfType<JObject>().ToArray() ?? Array.Empty<JObject>();
        int self = Array.FindIndex(players, p => ReadString(p["id"]) == _selfId);
        bool right = self >= 0 && players.Length > 1 && ReadString(players[(self + 1) % players.Length]["id"]) == id;
        return right ? new Rect(720, 209, 330, 144) : new Rect(230, 209, 330, 144);
    }

    private List<Rect> PlayedCardRects(string id, int count)
    {
        var result = new List<Rect>();
        Rect area = PlayArea(id);
        int columns = id == _selfId ? 20 : 10;
        for (int row = 0; row * columns < count; row++)
        {
            int n = Math.Min(columns, count - row * columns);
            float step = Mathf.Min(38, (area.width - 44) / Mathf.Max(1, n - 1));
            float width = (n - 1) * step + 44;
            float start = area.x + (id == _selfId ? (area.width - width) / 2 : area.x > 640 ? area.width - width : 0);
            for (int i = 0; i < n; i++) result.Add(new Rect(start + i * step, area.y + row * 72, 44, 62));
        }
        return result;
    }

    private void DrawHand(bool busy)
    {
        var hand = HandCards();
        GUI.Label(new Rect(200, 484, 700, 21), "我的手牌  " + hand.Count + " 张" + (_selected.Count > 0 ? "   /   已选 " + _selected.Count + " 张" : ""), Label(12, Dim, FontStyle.Normal));
        if (hand.Count == 0)
        {
            GUI.Label(new Rect(240, 558, 900, 55), Phase() == "finished" ? "本局手牌已出完" : "等待手牌…", Label(21, Dim, FontStyle.Normal, TextAnchor.MiddleCenter));
            return;
        }
        for (int i = 0; i < hand.Count; i++)
        {
            GUI.enabled = true;
            int card = hand[i];
            bool selected = _selected.Contains(card);
            Rect rect = HandRect(i, hand.Count, selected);
            DrawCard(rect, card, selected);
            GUI.enabled = !busy && (Phase() == "playing" || Phase() == "bidding");
            if (GUI.Button(HandHit(i, hand.Count, selected), "", GUIStyle.none))
            {
                if (!_selected.Add(card)) _selected.Remove(card);
            }
        }
        GUI.enabled = true;
    }

    private void DrawActions(bool busy, Action<string, JObject?> send, Action leave)
    {
        string phase = Phase();
        if (phase == "bidding")
        {
            for (int value = 0; value <= 3; value++)
            {
                GUI.enabled = ActionEnabled("bid" + value, busy);
                if (GUI.Button(ActionRect("bid" + value), value == 0 ? "不叫" : value + " 分", value == 3 ? GoldButton() : ActionButton()))
                    TrySend(send, "bid", new JObject { ["value"] = value });
            }
        }
        else if (phase == "playing")
        {
            GUI.enabled = ActionEnabled("pass", busy);
            if (GUI.Button(ActionRect("pass"), "不出", ActionButton()))
            {
                _selected.Clear();
                TrySend(send, "pass", null);
            }
            GUI.enabled = ActionEnabled("clear", busy);
            if (GUI.Button(ActionRect("clear"), "重选", ActionButton())) _selected.Clear();
            GUI.enabled = ActionEnabled("play", busy);
            if (GUI.Button(ActionRect("play"), "出  牌", GoldButton()))
                TrySend(send, "play", new JObject { ["cards"] = new JArray(_selected.OrderBy(CardSortKey).Select(card => JToken.FromObject(card))) });
        }
        else if (phase == "finished" || phase == "cancelled")
        {
            GUI.enabled = !busy;
            if (GUI.Button(new Rect(562, 432, 156, 44), "退出牌桌", GoldButton()))
            {
                _visible = false;
                leave();
            }
        }
        GUI.enabled = true;
    }

    private bool MyTurn() => ReadString(_state?["ddz"]?["turnId"]) == _selfId && _selfId.Length > 0;
    private bool ActionEnabled(string action, bool busy)
    {
        if (action == "minimize" || action == "reopen" || action == "leave") return true;
        if (busy) return false;
        if (action.StartsWith("bid", StringComparison.Ordinal))
        {
            if (Phase() != "bidding" || !MyTurn()) return false;
            int value = int.Parse(action.Substring(3));
            int high = (_state?["ddz"]?["bids"] as JArray)?.OfType<JObject>().Select(b => ReadInt(b["value"], 0)).DefaultIfEmpty(0).Max() ?? 0;
            return value == 0 || value > high;
        }
        if (Phase() != "playing") return false;
        return action switch
        {
            "clear" => _selected.Count > 0,
            "play" => MyTurn() && _selected.Count > 0,
            "pass" => MyTurn() && ReadBool(_state?["ddz"]?["canPass"]),
            _ => false
        };
    }

    private static Rect ActionRect(string action) => action switch
    {
        "minimize" => new Rect(1074, 43, 70, 34),
        "leave" => new Rect(1154, 43, 68, 34),
        "reopen" => new Rect(1158, 18, 88, 33),
        "pass" => new Rect(434, 432, 124, 44),
        "clear" => new Rect(578, 432, 124, 44),
        "play" => new Rect(722, 432, 124, 44),
        _ when action.StartsWith("bid", StringComparison.Ordinal) => new Rect(392 + int.Parse(action.Substring(3)) * 128, 432, 112, 44),
        _ => new Rect()
    };

    private static float HandStep(int count) => Mathf.Min(61f, 920f / Mathf.Max(1, count - 1));
    private static Rect HandRect(int index, int count, bool selected)
    {
        float step = HandStep(count);
        float start = 704 - ((count - 1) * step + 82) * .5f;
        return new Rect(start + index * step, selected ? 512 : 534, 82, 126);
    }
    private static Rect HandHit(int index, int count, bool selected)
    {
        var rect = HandRect(index, count, selected);
        if (index < count - 1) rect.width = HandStep(count);
        return rect;
    }

    internal JObject Diagnostics(bool busy)
    {
        float scale = Mathf.Min(Screen.width / DesignWidth, Screen.height / DesignHeight);
        var hand = HandCards();
        var actions = new JObject();
        foreach (string name in new[] { "bid0", "bid1", "bid2", "bid3", "play", "clear", "pass", "minimize", "reopen", "leave" })
            actions[name] = new JObject { ["rect"] = RectJson(ActionRect(name)), ["enabled"] = ActionEnabled(name, busy) };
        return new JObject
        {
            ["minimized"] = _minimized, ["selectedCardIds"] = new JArray(_selected.OrderBy(CardSortKey)),
            ["scale"] = scale, ["offsetX"] = (Screen.width - DesignWidth * scale) * .5f, ["offsetY"] = (Screen.height - DesignHeight * scale) * .5f,
            ["designWidth"] = DesignWidth, ["designHeight"] = DesignHeight,
            ["expanded"] = Expanded,
            ["wallet"] = _wallet?.DeepClone(), ["walletBalanceText"] = WalletBalanceText, ["settlementText"] = SettlementText(),
            ["bombMultiplier"] = ReadLong(_state?["ddz"]?["multiplier"], 1), ["settlementCap"] = ReadLong(_state?["ddz"]?["settlementCap"], 0),
            ["seats"] = new JArray(((_state?["players"] as JArray)?.OfType<JObject>() ?? Enumerable.Empty<JObject>()).Select(player =>
            {
                string id = ReadString(player["id"]);
                var played = _seatPlays.TryGetValue(id, out var observed) ? observed : new List<int>();
                return new JObject { ["id"] = id, ["headId"] = player["headId"], ["avatarLoaded"] = _avatars.Get(player) != null,
                    ["beanBalance"] = SeatBalance(player), ["beanBalanceText"] = SeatBalanceText(player),
                    ["landlord"] = id == ReadString(_state?["ddz"]?["landlordId"]), ["playArea"] = RectJson(PlayArea(id)),
                    ["playedCards"] = new JArray(played), ["playedCardRects"] = new JArray(PlayedCardRects(id, played.Count).Select(RectJson)) };
            })),
            ["hand"] = new JArray(hand.Select((card, i) => new JObject { ["cardId"] = card, ["selected"] = _selected.Contains(card),
                ["rect"] = RectJson(HandRect(i, hand.Count, _selected.Contains(card))), ["hit"] = RectJson(HandHit(i, hand.Count, _selected.Contains(card))) })),
            ["actions"] = actions
        };
    }
    private static JObject RectJson(Rect r) => new() { ["x"] = r.x, ["y"] = r.y, ["width"] = r.width, ["height"] = r.height };

    private void TrySend(Action<string, JObject?> send, string action, JObject? payload)
    {
        try { send(action, payload); }
        catch (Exception ex) { _notice = LocalizeNotice(ex.Message); }
    }

    private static string LocalizeNotice(string message)
    {
        if (message.Length == 0) return "";
        return message switch
        {
            "not_turn" or "NOT_TURN" => "还没轮到你行动",
            "invalid_cards" or "INVALID_CARDS" or "invalid_play" => "这组牌不能这样出",
            "must_follow" or "MUST_FOLLOW" => "需要跟上上一手牌型",
            "cannot_pass" or "CANNOT_PASS" => "当前不能过牌",
            "invalid_bid" or "INVALID_BID" => "叫分不符合当前规则",
            "already_finished" or "ALREADY_FINISHED" => "本局已经结束",
            "doudizhu_not_turn" => "还没轮到你行动",
            "doudizhu_bad_play" or "doudizhu_bad_cards" or "bad_cards" => "这组牌不能这样出",
            "doudizhu_not_beating" or "cards_not_strong" => "所选牌必须大过上一手",
            "cards_not_owned" => "所选牌不在你的手牌中，请重新选择",
            "doudizhu_cannot_pass" => "领出本轮第一手牌时不能过牌",
            "doudizhu_bad_bid" or "bad_bid" => "请选择不叫，或高于当前最高分的叫分",
            "empty_hand" => "已出完全部手牌",
            "left" => "有玩家退出，本局已取消",
            "disconnected" => "有玩家断线，本局已取消",
            "channel_left" => "有玩家离开频道，本局已取消",
            _ => message
        };
    }

    private static void ConsumePointer(Rect bounds)
    {
        Event current = Event.current;
        if (current == null || !bounds.Contains(current.mousePosition)) return;
        if (current.type == EventType.MouseDown || current.type == EventType.MouseUp)
            current.Use();
    }

    private void DrawCard(Rect rect, int card, bool selected)
    {
        Panel(new Rect(rect.x + 2, rect.y + 4, rect.width, rect.height), _shadowTexture!);
        Panel(rect, selected ? _goldTexture! : _mutedTexture!);
        float border = selected ? 3 : 1;
        Panel(new Rect(rect.x + border, rect.y + border, rect.width - border * 2, rect.height - border * 2), selected ? _cardSelectedTexture! : _cardTexture!);
        bool small = rect.width < 50;
        int rankSize = small ? 16 : rect.width < 70 ? 19 : 26;
        Color ink = CardIsRed(card) ? new Color(.79f, .15f, .19f) : new Color(.10f, .17f, .22f);
        string rank = card >= 52 ? card == 53 ? "大" : "小" : RankNames[card / 4 + 3];
        float pad = small ? 4 : 7;
        GUI.Label(new Rect(rect.x + pad, rect.y + 3, 39, rankSize + 9), rank, Label(rankSize, ink, FontStyle.Bold));
        var corner = new Rect(rect.x + pad, rect.y + rankSize + 10, rankSize - 2, rankSize - 2);
        if (card >= 52)
            GUI.Label(new Rect(corner.x, corner.y - 3, 33, rankSize + 6), "王", Label(rankSize - 1, ink, FontStyle.Bold));
        else
            GUI.DrawTexture(corner, _suitTextures[card % 4]!, ScaleMode.StretchToFill);
        if (!small)
        {
            float size = rect.width < 70 ? 29 : 40;
            var body = new Rect(rect.x + rect.width - size - 6, rect.y + rect.height - size - 13, size, size);
            if (card >= 52) GUI.Label(body, "王", Label((int)size, ink, FontStyle.Bold, TextAnchor.MiddleCenter));
            else GUI.DrawTexture(body, _suitTextures[card % 4]!, ScaleMode.StretchToFill);
        }
    }

    private GUIStyle Label(int size, Color color, FontStyle fontStyle, TextAnchor anchor = TextAnchor.MiddleLeft)
    {
        var key = (size, color, fontStyle, anchor);
        if (_labels.TryGetValue(key, out var cached)) return cached;
        var style = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fontStyle, alignment = anchor, clipping = TextClipping.Clip, padding = new RectOffset(0, 0, 0, 0) };
        style.normal.textColor = color;
        _labels[key] = style;
        return style;
    }

    private GUIStyle SmallButton() => ButtonStyle(_mutedTexture!, Cream, 13);
    private GUIStyle ActionButton() => ButtonStyle(_accentTexture!, Cream, 17);
    private GUIStyle GoldButton() => ButtonStyle(_goldTexture!, new Color(.18f, .11f, .03f), 19);
    private GUIStyle DangerButton() => ButtonStyle(_dangerTexture!, Cream, 13);

    private GUIStyle ButtonStyle(Texture2D background, Color text, int size)
    {
        if (!GUI.enabled) { background = _mutedTexture!; text = Dim; }
        var key = (background, size);
        if (_buttons.TryGetValue(key, out var cached)) return cached;
        var style = new GUIStyle(GUI.skin.button) { fontSize = size, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = new RectOffset(10, 10, 10, 10), padding = new RectOffset(0, 0, 0, 0) };
        style.normal.background = background;
        style.hover.background = background;
        style.active.background = _goldTexture;
        style.normal.textColor = text;
        style.hover.textColor = text;
        style.active.textColor = new Color(.18f, .11f, .03f);
        _buttons[key] = style;
        return style;
    }

    private void Panel(Rect rect, Texture2D texture)
    {
        if (!_boxes.TryGetValue(texture, out var style))
        {
            style = new GUIStyle { border = new RectOffset(10, 10, 10, 10) };
            style.normal.background = texture;
            _boxes[texture] = style;
        }
        GUI.Box(rect, "", style);
    }

    private void EnsureTextures()
    {
        if (_pixel != null) return;
        _pixel = MakeTexture(new Color(.04f, .08f, .09f));
        _panelTexture = MakeTexture(new Color(.035f, .075f, .09f, .99f));
        _panelLightTexture = MakeTexture(new Color(.055f, .12f, .14f));
        _accentTexture = MakeTexture(new Color(.10f, .38f, .32f));
        _goldTexture = MakeTexture(new Color(.96f, .70f, .29f));
        _mutedTexture = MakeTexture(new Color(.12f, .21f, .22f));
        _dangerTexture = MakeTexture(new Color(.32f, .15f, .16f));
        _cardTexture = MakeTexture(new Color(.98f, .97f, .91f));
        _cardSelectedTexture = MakeTexture(new Color(1f, .92f, .70f));
        _shadowTexture = MakeTexture(new Color(0, 0, 0, .30f));
        _feltTexture = MakeFelt();
        _crownTexture = MakeCrown();
        for (int suit = 0; suit < _suitTextures.Length; suit++) _suitTextures[suit] = MakeSuit(suit);
    }

    // Keep standard card symbols independent of the game's font glyph coverage.
    private static Texture2D MakeCrown()
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            float u = (x + .5f) / size, v = (y + .5f) / size;
            bool baseBand = v >= .10f && v <= .24f && u >= .16f && u <= .84f;
            float top = u < .3f ? .86f - (u - .08f) * 1.5f : u < .5f ? .53f + (u - .3f) * 1.8f : u < .7f ? .89f - (u - .5f) * 1.8f : .53f + (u - .7f) * 1.5f;
            bool body = u >= .08f && u <= .92f && v >= .28f && v <= top && u >= .16f - (v - .28f) * .13f && u <= .84f + (v - .28f) * .13f;
            texture.SetPixel(x, y, baseBand || body ? Gold : new Color(0, 0, 0, 0));
        }
        texture.Apply(false, true);
        return texture;
    }

    private static Texture2D MakeSuit(int suit)
    {
        const int size = 64;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        Color ink = suit == 1 || suit == 2 ? new Color(.79f, .15f, .19f) : new Color(.10f, .17f, .22f);
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            int inside = 0;
            for (int sy = 0; sy < 2; sy++) for (int sx = 0; sx < 2; sx++)
                if (SuitContains(suit, (x + .25f + sx * .5f) / size, (y + .25f + sy * .5f) / size)) inside++;
            Color pixel = ink; pixel.a = inside * .25f;
            texture.SetPixel(x, y, pixel);
        }
        texture.Apply(false, true);
        return texture;
    }

    private static bool SuitContains(int suit, float x, float y)
    {
        static bool Circle(float x, float y, float cx, float cy) => (x - cx) * (x - cx) + (y - cy) * (y - cy) <= .23f * .23f;
        static bool Heart(float x, float y) => Circle(x, y, .29f, .67f) || Circle(x, y, .71f, .67f) ||
            y >= .05f && y <= .67f && Math.Abs(x - .5f) <= .44f * (y - .05f) / .62f;
        bool stem = y >= .04f && y <= .43f && Math.Abs(x - .5f) <= .21f * (.43f - y) / .39f;
        return suit switch
        {
            0 => Heart(x, 1f - y) || stem,
            1 => Heart(x, y),
            2 => Math.Abs(x - .5f) / .44f + Math.Abs(y - .5f) / .47f <= 1f,
            _ => Circle(x, y, .5f, .73f) || Circle(x, y, .28f, .42f) || Circle(x, y, .72f, .42f) || stem
        };
    }

    private static Texture2D MakeTexture(Color color)
    {
        const int size = 32;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        for (int y = 0; y < size; y++) for (int x = 0; x < size; x++)
        {
            float dx = Mathf.Max(0, Mathf.Max(9 - x, x - 22));
            float dy = Mathf.Max(0, Mathf.Max(9 - y, y - 22));
            float alpha = Mathf.Clamp01(10 - Mathf.Sqrt(dx * dx + dy * dy));
            Color c = color; c.a *= alpha;
            texture.SetPixel(x, y, c);
        }
        texture.Apply(false, true);
        return texture;
    }

    private static Texture2D MakeFelt()
    {
        const int width = 512, height = 256;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        for (int y = 0; y < height; y++) for (int x = 0; x < width; x++)
        {
            float dx = (x - width * .5f) / (width * .5f - 2);
            float dy = (y - height * .5f) / (height * .5f - 2);
            float r = Mathf.Sqrt(dx * dx + dy * dy);
            Color c = Color.Lerp(new Color(.065f, .31f, .25f), new Color(.025f, .16f, .15f), Mathf.Clamp01(r));
            if (r > .974f) c = new Color(.34f, .34f, .21f);
            else if (r > .957f) c = new Color(.10f, .21f, .19f);
            c.a = Mathf.Clamp01((1f - r) * 100f);
            texture.SetPixel(x, y, c);
        }
        texture.Apply(false, true);
        return texture;
    }

    private string Phase() => ReadString(_state?["phase"]);
    private string PhaseCaption() => Phase() switch
    {
        "bidding" => "叫分阶段 · 选择你的分数",
        "playing" => "出牌中",
        "finished" => "本局结算",
        "cancelled" => "牌局已取消",
        _ => "等待牌局状态"
    };

    private string WinnerText()
    {
        string side = ReadString(_state?["ddz"]?["winnerSide"]);
        return side switch
        {
            "landlord" => "地主胜利",
            "farmers" => "农民胜利",
            _ => "本局结束"
        };
    }

    private Color CountdownColor()
    {
        long left = RemainingMs();
        return left <= 3000 ? new Color(1f, .34f, .30f) : left <= 10000 ? new Color(1f, .75f, .28f) : new Color(.44f, .88f, .98f);
    }

    private string CountdownText()
    {
        long left = RemainingMs();
        if (left <= 0 || ReadLong(_state?["ddz"]?["deadlineMs"], 0) <= 0) return "";
        return "剩余 " + (left / 1000 + 1) + " 秒";
    }

    private long RemainingMs()
    {
        long deadline = ReadLong(_state?["ddz"]?["deadlineMs"], 0);
        if (deadline <= 0) return 0;
        long now = _serverNowMs + (long)((Time.realtimeSinceStartup - _serverSampleRealtime) * 1000f);
        return deadline - now;
    }

    private List<int> HandCards()
    {
        var cards = Cards(_state?["ddz"]?["hand"]);
        cards.Sort((left,right)=>CardSortKey(right).CompareTo(CardSortKey(left)));
        return cards;
    }

    private static List<int> Cards(JToken? token)
    {
        if (token is not JArray array) return new List<int>();
        return array.Values<int>().Where(x => x >= 0 && x <= 53).ToList();
    }

    private static int CardSortKey(int card) => card >= 52 ? 100 + card : (card / 4 + 3) * 4 + card % 4;

    private static string CardLabel(int card)
    {
        if (card == 52) return "小王";
        if (card == 53) return "大王";
        int rank = card / 4 + 3;
        string suit = new[] { "♠", "♥", "♦", "♣" }[card % 4];
        return (rank >= 0 && rank < RankNames.Length ? RankNames[rank] : rank.ToString()) + suit;
    }

    private static bool CardIsRed(int card) => card == 53 || card < 52 && (card % 4 == 1 || card % 4 == 2);

    private string PlayerName(string id)
    {
        var players = (_state?["players"] as JArray)?.OfType<JObject>();
        return players?.FirstOrDefault(p => ReadString(p["id"]) == id) is JObject player ? (ReadString(player["nick"]) is string nick && nick.Length > 0 ? nick : "玩家") : "玩家";
    }

    private static bool IsDoudizhuPhase(JObject state)
    {
        if (ReadString(state["gameType"]) != "doudizhu") return false;
        string phase = ReadString(state["phase"]);
        return phase == "bidding" || phase == "playing" || phase == "finished" || phase == "cancelled";
    }

    private static string ReadString(JToken? token) => token?.Type == JTokenType.Null || token == null ? "" : (string?)token ?? "";
    private static int ReadInt(JToken? token, int fallback) => token == null || token.Type == JTokenType.Null ? fallback : (int?)token ?? fallback;
    private static long ReadLong(JToken? token, long fallback) => token == null || token.Type == JTokenType.Null ? fallback : (long?)token ?? fallback;
    private static bool ReadBool(JToken? token) => token != null && token.Type != JTokenType.Null && (bool?)token == true;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Clear();
        DestroyTexture(ref _pixel);
        DestroyTexture(ref _panelTexture);
        DestroyTexture(ref _panelLightTexture);
        DestroyTexture(ref _accentTexture);
        DestroyTexture(ref _goldTexture);
        DestroyTexture(ref _mutedTexture);
        DestroyTexture(ref _dangerTexture);
        DestroyTexture(ref _cardTexture);
        DestroyTexture(ref _cardSelectedTexture);
        DestroyTexture(ref _feltTexture);
        DestroyTexture(ref _shadowTexture);
        DestroyTexture(ref _crownTexture);
        _avatars.Dispose();
        for (int i = 0; i < _suitTextures.Length; i++) DestroyTexture(ref _suitTextures[i]);
        _labels.Clear(); _boxes.Clear(); _buttons.Clear();
    }

    private static void DestroyTexture(ref Texture2D? texture)
    {
        if (texture == null) return;
        UnityEngine.Object.Destroy(texture);
        texture = null;
    }
}
