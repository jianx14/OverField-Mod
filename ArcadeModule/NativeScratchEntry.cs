using Il2Cpp;
using Il2CppInutan;
using Il2CppTMPro;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UObject = UnityEngine.Object;

namespace ArcadeModule;

internal sealed class NativeScratchEntry : IDisposable
{
    private const string MiniGamesMenuButton = "Canvas/Rect/游戏厅选择/玩法列表/Scroll View/Viewport/Content/小游戏/按钮";
    private const string CardName = "ArcadeNativeScratchCard";
    private const string CardTitle = "刮刮乐";

    private readonly Action _openScratch;
    private UI_GameSelect_ViewCtrl? _controller;
    private UGUI_Variables? _card;
    private UGUI_ButtonEvent? _entry;
    private TMP_Text? _title;
    private Callback<Il2CppSystem.Object>? _listener;
    private Texture2D? _poster;
    private Sprite? _sprite;
    private int _index = -1;
    private float _nextRefresh;
    private int _openCount;
    private bool _installed;
    private bool _disposed;
    private bool _opening;
    private string? _lastError;

    internal NativeScratchEntry(Action openScratch)
    {
        _openScratch = openScratch ?? throw new ArgumentNullException(nameof(openScratch));
    }

    internal void Install()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(NativeScratchEntry));
        _installed = true;
        Tick();
    }

    internal void Tick()
    {
        if (!_installed || Time.unscaledTime < _nextRefresh) return;
        _nextRefresh = Time.unscaledTime + .15f;
        Refresh();
    }

    private void Refresh()
    {
        try
        {
            var hall = SingletonMonoUI<UIGameSelectSystem>._Instance;
            var view = hall == null ? null : hall._ViewAPI;
            var branch = MiniGamesBranch(view);
            if (hall == null || !hall.IsActive || branch == null || !branch.gameObject.activeInHierarchy) return;
            var controller = view!.Ctrl;
            if (_controller != null && _controller.Pointer != controller.Pointer) RemoveCard();
            var cards = controller.field_Private_List_1_UGUI_Variables_0;
            if (_card != null && cards != null && _index >= 0 && _index < cards.Count &&
                cards[_index] != null && cards[_index].Pointer == _card.Pointer && _card.gameObject.activeInHierarchy &&
                _entry != null && _entry.isActiveAndEnabled && _title != null && _title.text == CardTitle)
            {
                HideDuplicateCards(controller, _index);
                return;
            }
            BindCard(controller, branch);
            _lastError = null;
        }
        catch (Exception ex)
        {
            if (_lastError == ex.Message) return;
            _lastError = ex.Message;
            Debug.LogWarning("[Arcade] 刮刮乐 menu entry: " + ex);
        }
    }

    private static UGUI_Variables? MiniGamesBranch(UI_GameSelect_ViewAPI? view)
    {
        if (view == null || !view.gameObject.scene.IsValid() || view.Ctrl == null) return null;
        // Original field name: 小游戏组件. The first UGUI_Variables field belongs to the hall selector.
        return view.Ctrl.field_Public_UGUI_Variables_1;
    }

    private void BindCard(UI_GameSelect_ViewCtrl controller, UGUI_Variables branch)
    {
        var cards = controller.field_Private_List_1_UGUI_Variables_0;
        int count = cards?.Count ?? 0;
        int index = count;
        // SetListCount retains pooled slots even when it hides every card on close.
        // Reuse our slot or a free native slot before allocating another one.
        for (int i = count - 1; i >= 0; i--)
        {
            var candidate = cards![i];
            if (candidate == null) break;
            if (candidate.gameObject.activeSelf && !IsScratchCard(candidate)) break;
            index = i;
        }
        _entry = null;
        _title = null;
        _card = null;
        _index = -1;
        try
        {
            if (index == count)
            {
                controller.Set_RestaurantGame_ListCount(index + 1);
                cards = controller.field_Private_List_1_UGUI_Variables_0;
            }
            if (cards == null || cards.Count <= index || cards[index] == null)
                throw new InvalidOperationException("小游戏卡片列表尚未加载。");
            var card = cards[index];
            if (!card.transform.IsChildOf(branch.transform))
                throw new InvalidOperationException("小游戏卡片不在小游戏界面下。");
            _card = card;
            _controller = controller;
            _index = index;
            _card.gameObject.name = CardName;
            _listener ??= new Action<Il2CppSystem.Object>(_ => Open());
            card.gameObject.SetActive(true);
            controller.Set_RestaurantGame_ListInfo(index, CardSprite(), false, "1人", CardTitle, "单机本地");
            controller.Set_RestaurantGame_ListButton(index, _listener, null);
            _title = ScratchTitle(card);
            _entry = card.GetComponentsInChildren<UGUI_ButtonEvent>(true).FirstOrDefault(b => b.isActiveAndEnabled);
            if (_entry == null) throw new InvalidOperationException("小游戏卡片没有可用的点击区域。");
            HideDuplicateCards(controller, index);
        }
        catch
        {
            RemoveCard();
            throw;
        }
    }

    private static TMP_Text? ScratchTitle(UGUI_Variables card) =>
        card.GetComponentsInChildren<TMP_Text>(true).FirstOrDefault(text => text.text == CardTitle);

    private static bool IsScratchCard(UGUI_Variables card) => card.gameObject.name == CardName && ScratchTitle(card) != null;

    private static void HideDuplicateCards(UI_GameSelect_ViewCtrl controller, int keepIndex)
    {
        var cards = controller.field_Private_List_1_UGUI_Variables_0;
        if (cards == null) return;
        for (int i = 0; i < cards.Count; i++)
        {
            var card = cards[i];
            if (i == keepIndex || card == null || !card.gameObject.activeSelf || !IsScratchCard(card)) continue;
            controller.Set_RestaurantGame_ListButton(i, null, null);
            card.gameObject.SetActive(false);
        }
    }

    private Sprite CardSprite()
    {
        if (_sprite != null) return _sprite;
        var art = ScratchCardPoster.Create();
        const int width = 512, height = 700;
        var pixels = new Color32[width * height];
        try
        {
            var source = art.GetPixels32();
            int artWidth = art.width, artHeight = art.height;
            // The native Mini Games prefab positions its labels over these bands.
            const int left = 33, right = 470, bottom = 28, top = 695, border = 6;
            const int footerTop = 160, headerBottom = 614;
            for (int y = bottom; y < top; y++)
            for (int x = left; x < right; x++)
            {
                Color32 color;
                if (x < left + border || x >= right - border || y < bottom + border || y >= top - border)
                    color = new Color32(255, 250, 233, 255);
                else if (y >= headerBottom)
                    color = new Color32(221, 14, 36, 255);
                else if (y < footerTop)
                    color = new Color32(250, 175, 9, 255);
                else
                {
                    int sx = (x - left - border) * artWidth / (right - left - 2 * border);
                    int sy = (y - footerTop) * artHeight / (headerBottom - footerTop);
                    color = source[sy * artWidth + sx];
                }
                pixels[y * width + x] = color;
            }
        }
        finally { UObject.Destroy(art); }
        _poster = new Texture2D(width, height, TextureFormat.RGBA32, false) { name = CardName, wrapMode = TextureWrapMode.Clamp };
        _poster.SetPixels32(pixels);
        _poster.Apply();
        _sprite = Sprite.Create(_poster, new Rect(0, 0, width, height), new Vector2(.5f, .5f));
        return _sprite;
    }

    private void Open()
    {
        if (!_installed || _opening || _entry == null || !_entry.isActiveAndEnabled) return;
        var hall = SingletonMonoUI<UIGameSelectSystem>._Instance;
        if (hall == null || !hall.IsActive) return;

        _opening = true;
        try
        {
            _openScratch();
            _openCount++;
        }
        catch (Exception ex)
        {
            Debug.LogError("[Arcade] Could not open 刮刮乐: " + ex);
        }
        finally { _opening = false; }
    }

    internal JObject Verify(string action)
    {
        if (!_installed) throw new InvalidOperationException("The 刮刮乐 menu entry is not installed.");
        var hall = SingletonMonoUI<UIGameSelectSystem>._Instance;
        var view = hall == null ? null : hall._ViewAPI;
        if (action == "mini")
        {
            var button = view == null ? null : view.transform.Find(MiniGamesMenuButton)?.GetComponent<UGUI_ButtonEvent>();
            if (button == null || !button.isActiveAndEnabled || EventSystem.current == null)
                throw new InvalidOperationException("Open the native 游戏厅 selector before pressing 小游戏.");
            var pointer = new PointerEventData(EventSystem.current);
            button.OnPointerDown(pointer);
            button.OnPointerUp(pointer);
            button.OnPointerClick(pointer);
        }
        else if (action != "status" && action != "press")
            throw new ArgumentException("Expected status, mini or press.", nameof(action));

        Refresh();
        if (action == "press")
        {
            if (_entry == null || !_entry.isActiveAndEnabled || EventSystem.current == null)
                throw new InvalidOperationException("Open 小游戏 before pressing 刮刮乐.");
            var pointer = new PointerEventData(EventSystem.current) { button = PointerEventData.InputButton.Left };
            _entry.OnPointerDown(pointer);
            _entry.OnPointerUp(pointer);
            _entry.OnPointerClick(pointer);
        }

        var branch = MiniGamesBranch(view);
        var cards = view?.Ctrl?.field_Private_List_1_UGUI_Variables_0;
        int activeCards = 0;
        if (cards != null)
            foreach (var card in cards)
                if (card != null && card.gameObject.activeInHierarchy && IsScratchCard(card)) activeCards++;
        return new JObject
        {
            ["hallActive"] = hall != null && hall.IsActive,
            ["miniGamesActive"] = branch != null && branch.gameObject.activeInHierarchy,
            ["entryActive"] = _entry != null && _entry.isActiveAndEnabled,
            ["entryObject"] = _card == null ? null : _card.gameObject.name,
            ["entryIndex"] = _index,
            ["nativeItems"] = cards?.Count,
            ["activeScratchCards"] = activeCards,
            ["openCount"] = _openCount,
            ["lastError"] = _lastError
        };
    }

    private void RemoveCard()
    {
        var controller = _controller;
        var card = _card;
        int index = _index;
        _controller = null;
        _card = null;
        _entry = null;
        _title = null;
        _index = -1;
        if (controller == null || card == null || index < 0) return;
        var cards = controller.field_Private_List_1_UGUI_Variables_0;
        if (cards == null || cards.Count <= index || cards[index] == null || cards[index].Pointer != card.Pointer ||
            !IsScratchCard(card)) return;
        controller.Set_RestaurantGame_ListButton(index, null, null);
        card.gameObject.SetActive(false);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _installed = false;
        try { RemoveCard(); }
        finally
        {
            if (_sprite != null) UObject.Destroy(_sprite);
            if (_poster != null) UObject.Destroy(_poster);
            _listener = null;
        }
    }
}
