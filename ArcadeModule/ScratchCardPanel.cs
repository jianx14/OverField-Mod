using UnityEngine;

namespace ArcadeModule;

/// <summary>A modal scratch ticket. The coating is visual; the paid ticket and prize live in the wallet.</summary>
internal sealed class ScratchCardPanel
{
    private const int Columns = 30, Rows = 10, Cell = 17;
    private const int RevealAt = Columns * Rows * 3 / 5;
    private static readonly Rect Foil = new(145, 240, Columns * Cell, Rows * Cell);
    private static readonly Color Panel = new(.10f, .07f, .22f);
    private static readonly Color Border = new(.35f, .24f, .61f);
    private static readonly Color Ink = new(.19f, .09f, .27f);
    private static readonly Color Lilac = new(.79f, .74f, .93f);
    private static readonly Color Gold = new(1f, .80f, .36f);
    private static readonly Color FoilLight = new(.74f, .71f, .84f);
    private static readonly Color FoilDark = new(.68f, .65f, .80f);
    private readonly DoudizhuWallet _wallet;
    private readonly Action _walletChanged;
    private readonly bool[,] _scratched = new bool[Columns, Rows];
    private string? _ticketId;
    private string _notice = "";
    private int? _prize;
    private int _removed;
    private Vector2? _previous;
    private bool _dragging;
    private GUIStyle? _title, _muted, _value, _ticketTitle, _ticketText, _button, _secondary;

    internal bool Visible { get; private set; }

    internal ScratchCardPanel(DoudizhuWallet wallet, Action walletChanged)
    {
        _wallet = wallet;
        _walletChanged = walletChanged;
    }

    internal void Open()
    {
        _wallet.RefreshScratch();
        SyncTicket(_wallet.ScratchStatus().TicketId);
        _notice = "";
        Visible = true;
    }

    internal void Close()
    {
        Visible = false;
        StopDrag();
    }

    internal void Draw()
    {
        if (!Visible) return;
        var state = _wallet.ScratchStatus();
        SyncTicket(state.TicketId);
        var oldMatrix = GUI.matrix;
        var oldColor = GUI.color;
        var oldContent = GUI.contentColor;
        var oldBackground = GUI.backgroundColor;
        var oldEnabled = GUI.enabled;
        try
        {
            GUI.color = GUI.contentColor = GUI.backgroundColor = Color.white;
            GUI.enabled = true;
            GUI.matrix = Matrix4x4.identity;
            Fill(new Rect(0, 0, Screen.width, Screen.height), new Color(.03f, .02f, .10f, .78f));
            float scale = Mathf.Min(Screen.width / 920f, Screen.height / 690f);
            GUI.matrix = Matrix4x4.TRS(new Vector3((Screen.width - 800 * scale) * .5f,
                (Screen.height - 620 * scale) * .5f, 0), Quaternion.identity, new Vector3(scale, scale, 1));
            EnsureStyles();

            Fill(new Rect(0, 0, 800, 620), Border);
            Fill(new Rect(2, 2, 796, 616), Panel);
            Fill(new Rect(2, 2, 796, 6), Gold);
            GUI.Label(new Rect(36, 31, 300, 61), "刮刮乐", _title!);
            GUI.Label(new Rect(38, 92, 380, 29), "小游戏  /  单机本地", _muted!);
            Fill(new Rect(484, 44, 178, 47), Border);
            GUI.Label(new Rect(496, 44, 156, 47), state.Available ? "金币  " + Coins(state.Balance) : "金币暂不可用", _value!);
            if (GUI.Button(new Rect(676, 44, 88, 47), "返回", _secondary!) ||
                Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                Event.current.Use();
                Close();
                return;
            }

            DrawTicket();
            if (_ticketId != null) DrawPending();
            else DrawPurchase(state);
            GUI.enabled = true;
            GUI.Label(new Rect(40, 553, 720, 25), "中奖概率  100 金币 30% · 250 金币 12% · 800 金币 2.5% · 2,000 金币 0.5%", _muted!);
            GUI.Label(new Rect(40, 580, 720, 25), "未中奖 55%  ·  金币与斗地主共用", _muted!);
            ConsumePointer();
        }
        finally
        {
            GUI.matrix = oldMatrix;
            GUI.color = oldColor;
            GUI.contentColor = oldContent;
            GUI.backgroundColor = oldBackground;
            GUI.enabled = oldEnabled;
        }
    }

    private void DrawTicket()
    {
        Fill(new Rect(101, 146, 598, 309), Ink);
        Fill(new Rect(105, 148, 590, 300), Gold);
        Fill(new Rect(105, 148, 590, 70), new Color(1f, .64f, .32f));
        for (int i = 0; i < 9; i++)
        {
            Fill(new Rect(105, 167 + 31 * i, 10, 12), Panel);
            Fill(new Rect(685, 167 + 31 * i, 10, 12), Panel);
        }
        GUI.Label(new Rect(145, 162, 510, 44), "幸运奖券", _ticketTitle!);
        Fill(new Rect(Foil.x - 3, Foil.y - 3, Foil.width + 6, Foil.height + 6), Ink);
        if (_prize is int prize)
        {
            Fill(Foil, new Color(1f, .91f, .61f));
            GUI.Label(Foil, prize > 0 ? "+ " + Coins(prize) + " 金币" : "这张未中奖", _ticketTitle!);
        }
        else if (_ticketId == null)
        {
            Fill(Foil, FoilLight);
            GUI.Label(Foil, "最高可中  2,000 金币", _ticketTitle!);
        }
        else
        {
            Fill(Foil, new Color(1f, .91f, .61f));
            for (int row = 0; row < Rows; row++)
            {
                // Batch contiguous coating tiles to reduce draw calls while dragging.
                for (int column = 0; column < Columns;)
                {
                    if (_scratched[column, row]) { column++; continue; }
                    int start = column++;
                    while (column < Columns && !_scratched[column, row]) column++;
                    Fill(new Rect(Foil.x + start * Cell, Foil.y + row * Cell, (column - start) * Cell, Cell),
                        row % 2 == 0 ? FoilLight : FoilDark);
                }
            }
            if (_removed == 0) GUI.Label(Foil, "按住鼠标左键拖动刮开", _ticketText!);
        }
    }

    private void DrawPending()
    {
        HandleDrag();
        float progress = Mathf.Min(1f, _removed / (float)RevealAt);
        Fill(new Rect(108, 480, 360, 9), Border);
        Fill(new Rect(108, 480, 360 * progress, 9), Gold);
        GUI.Label(new Rect(108, 496, 382, 29), _notice.Length > 0 ? _notice : $"开奖进度  {Mathf.FloorToInt(progress * 100)}%", _muted!);
        if (GUI.Button(new Rect(516, 472, 178, 54), progress == 1f ? "领取结果" : "直接刮开", _secondary!))
        {
            _removed = RevealAt;
            Claim();
        }
    }

    private void DrawPurchase(DoudizhuWallet.ScratchState state)
    {
        bool canBuy = DoudizhuWallet.CanBuyScratch(state.Balance);
        string message = _notice.Length > 0 ? _notice : !state.Available ? "请检查钱包后重试" :
            !canBuy ? "金币不足（购票后需至少留 1 金币）" : "购票后可随时回来继续刮";
        GUI.Label(new Rect(108, 484, 385, 30), message, _muted!);
        GUI.enabled = state.Available && canBuy;
        if (GUI.Button(new Rect(456, 472, 238, 54), $"{(_prize.HasValue ? "再买一张" : "购票")} · {DoudizhuWallet.ScratchPrice} 金币", _button!))
        {
            var result = _wallet.BuyScratch();
            SyncTicket(_wallet.ScratchStatus().TicketId);
            if (result == DoudizhuWallet.ScratchResult.Success)
            {
                _walletChanged();
                _notice = "";
            }
            else _notice = result == DoudizhuWallet.ScratchResult.InsufficientCoins ? "金币不足" : "暂时无法购票，请重新打开后重试";
        }
    }

    private void HandleDrag()
    {
        var e = Event.current;
        if (e.rawType == EventType.MouseUp) { StopDrag(); return; }
        if (_removed >= RevealAt || e.button != 0) return;
        Vector2 at = e.mousePosition;
        if (e.type == EventType.MouseDown && Foil.Contains(at)) _dragging = true;
        if (!_dragging || e.type is not (EventType.MouseDown or EventType.MouseDrag)) return;
        if (!Foil.Contains(at)) { _previous = null; e.Use(); return; }
        Vector2 from = _previous ?? at;
        int samples = Mathf.Max(1, Mathf.CeilToInt(Vector2.Distance(from, at) / (Cell * .45f)));
        for (int i = 0; i <= samples; i++) RemoveCoating(Vector2.Lerp(from, at, i / (float)samples));
        _previous = at;
        e.Use();
        if (_removed >= RevealAt) Claim();
    }

    private void RemoveCoating(Vector2 at)
    {
        int x = Mathf.FloorToInt((at.x - Foil.x) / Cell);
        int y = Mathf.FloorToInt((at.y - Foil.y) / Cell);
        for (int row = Mathf.Max(0, y - 2); row <= Mathf.Min(Rows - 1, y + 2); row++)
        for (int column = Mathf.Max(0, x - 2); column <= Mathf.Min(Columns - 1, x + 2); column++)
        {
            int dx = column - x, dy = row - y;
            if (dx * dx + dy * dy > 5 || _scratched[column, row]) continue;
            _scratched[column, row] = true;
            _removed++;
        }
    }

    private void Claim()
    {
        if (_ticketId == null) return;
        StopDrag();
        var result = _wallet.ClaimScratch(_ticketId, out int prize);
        SyncTicket(_wallet.ScratchStatus().TicketId);
        if (result == DoudizhuWallet.ScratchResult.Success)
        {
            _prize = prize;
            _notice = prize > 0 ? "奖金已存入钱包" : "本次奖券已结算";
            _walletChanged();
        }
        else _notice = result == DoudizhuWallet.ScratchResult.TicketChanged ? "奖券状态已更新" : "兑奖存档失败，点击重试";
    }

    private void SyncTicket(string? id)
    {
        if (_ticketId == id) return;
        _ticketId = id;
        _prize = null;
        _removed = 0;
        Array.Clear(_scratched, 0, _scratched.Length);
        StopDrag();
    }

    private void StopDrag() { _dragging = false; _previous = null; }

    private static string Coins(long amount) => amount.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);

    private static void Fill(Rect rect, Color color)
    {
        if (Event.current.type != EventType.Repaint || rect.width <= 0) return;
        GUI.color = color;
        GUI.DrawTexture(rect, Texture2D.whiteTexture);
        GUI.color = Color.white;
    }

    private static void ConsumePointer()
    {
        var e = Event.current;
        if (e.type is EventType.MouseDown or EventType.MouseUp or EventType.MouseDrag or EventType.ScrollWheel) e.Use();
    }

    private void EnsureStyles()
    {
        if (_title != null) return;
        _title = Style(GUI.skin.label, 48, Color.white, TextAnchor.MiddleLeft);
        _muted = Style(GUI.skin.label, 16, Lilac, TextAnchor.MiddleLeft, false);
        _value = Style(GUI.skin.label, 20, Gold, TextAnchor.MiddleCenter);
        _ticketTitle = Style(GUI.skin.label, 33, Ink, TextAnchor.MiddleCenter);
        _ticketText = Style(GUI.skin.label, 25, Ink, TextAnchor.MiddleCenter);
        _button = Style(GUI.skin.button, 18, Gold, TextAnchor.MiddleCenter);
        _secondary = Style(GUI.skin.button, 18, Color.white, TextAnchor.MiddleCenter);
    }

    private static GUIStyle Style(GUIStyle basis, int size, Color text, TextAnchor alignment, bool bold = true)
    {
        var result = new GUIStyle(basis) { fontSize = size, fontStyle = bold ? FontStyle.Bold : FontStyle.Normal, alignment = alignment };
        result.normal.textColor = result.hover.textColor = result.active.textColor = result.focused.textColor = text;
        return result;
    }
}
