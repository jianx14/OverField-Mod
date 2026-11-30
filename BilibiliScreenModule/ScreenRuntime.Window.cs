using UnityEngine;

namespace BilibiliScreenModule;

internal sealed partial class ScreenRuntime
{
    private readonly FloatingPanelLayout _panelWindow = new(), _miniWindow = new();
    private bool _compact;
    private float _panelScale = 1.25f;
    private int _windowDragControl;

    private string _screenWidthInput = "4";
    private void ResizeScreen(double width)
    {
        if (!Owner) { Notice("屏幕尺寸仅拥有者可调整，其他玩家自动同步"); return; }
        if (!double.IsFinite(width) || width < .1 || width > 100)
        { Notice("屏幕宽度须为 0.1–100 米"); return; }
        Send((client, channel, token) => client.ResizeScreenAsync(channel, width, token));
    }
    private void ApplyScreenWidth()
    {
        if (!double.TryParse(_screenWidthInput, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var width))
        { Notice("请输入屏幕宽度（米），小数使用英文点，如 6.5"); return; }
        ResizeScreen(width);
    }
    private void DrawScreenSize(bool enabled)
    {
        double width = _state?.Placement?.Width ?? 4;
        PanelFill(new Rect(20, 622, 600, 48), PanelCard);
        GUI.Label(new Rect(32, 630, 148, 32), "屏幕宽 " + width.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture) + "m", _panelText!);
        GUI.enabled = enabled && Owner && !_busy && !_unsupported;
        if (PanelButton(new Rect(184, 630, 70, 32), "−25%")) ResizeScreen(Math.Max(.1, width * .75));
        if (PanelButton(new Rect(260, 630, 70, 32), "+25%")) ResizeScreen(Math.Min(100, width * 1.25));
        _screenWidthInput = GUI.TextField(new Rect(340, 630, 80, 32), _screenWidthInput, 12, _panelInput!);
        if (PanelButton(new Rect(428, 630, 76, 32), "应用")) ApplyScreenWidth();
        if (PanelButton(new Rect(512, 630, 96, 32), "默认4m")) ResizeScreen(4);
        GUI.enabled = enabled;
    }
    private void CancelWindowDrag()
    {
        _panelWindow.CancelDrag(); _miniWindow.CancelDrag();
        if (_windowDragControl != 0 && GUIUtility.hotControl == _windowDragControl) GUIUtility.hotControl = 0;
        _windowDragControl = 0;
    }
    private void ToggleCompact()
    {
        CancelTimeline(); CancelWindowDrag(); _compact = !_compact;
    }
    private void ChangePanelScale(float amount)
    {
        CancelTimeline(); CancelWindowDrag();
        _panelScale = Math.Clamp(_panelScale + amount, 1, 1.75f);
    }
    // Called in screen coordinates, before assigning the panel's GUI.matrix.
    private void DrawWindowDrag(FloatingPanelLayout window)
    {
        int id = GUIUtility.GetControlID(0x4246574e, FocusType.Passive);
        var ev = Event.current;
        if (!Application.isFocused || (window.Dragging && GUIUtility.hotControl != id)) CancelWindowDrag();
        var header = new Rect(window.Left, window.Top, (_compact ? 190 : 440) * window.Scale, 44 * window.Scale);
        if (ev.type == EventType.MouseDown && ev.button == 0 && GUI.enabled && GUIUtility.hotControl == 0 && header.Contains(ev.mousePosition))
        {
            CancelTimeline(); window.BeginDrag(ev.mousePosition.x, ev.mousePosition.y);
            _windowDragControl = id; GUIUtility.hotControl = id; GUIUtility.keyboardControl = 0; ev.Use();
        }
        else if (window.Dragging && GUIUtility.hotControl == id)
        {
            if (ev.type == EventType.MouseDrag)
            { window.DragTo(ev.mousePosition.x, ev.mousePosition.y); ev.Use(); }
            else if (ev.rawType == EventType.MouseUp && ev.button == 0)
            { window.DragTo(ev.mousePosition.x, ev.mousePosition.y); CancelWindowDrag(); ev.Use(); }
        }
    }
    private void DrawCompactPanel(bool enabled)
    {
        GUI.Label(new Rect(12, 6, 178, 34), "B站共看 · 拖动", _panelText!);
        if (PanelButton(new Rect(198, 8, 84, 30), "展开", true)) ToggleCompact();
        if (PanelButton(new Rect(290, 8, 58, 30), "隐藏")) Hide();
        string label = CurrentMediaTitle;
        GUI.Label(new Rect(12, 44, 336, 26), label, _panelMuted!);
        GUI.enabled = enabled && Owner && !_busy && !_unsupported && (_state?.LiveRoomId > 0 || !string.IsNullOrEmpty(_state?.Bvid));
        if (PanelButton(new Rect(12, 78, 100, 34), _state?.IsPlaying == true ? "暂停" : "播放", true)) Command(_state?.IsPlaying == true ? "bili pause" : "bili play");
        GUI.enabled = enabled && _state?.Exists == true;
        if (PanelButton(new Rect(120, 78, 100, 34), "本机重连")) Command("bili retry");
        GUI.enabled = enabled;
        GUI.Label(new Rect(232, 78, 116, 34), _loading ? "连接中…" : _state?.IsPlaying == true ? "正在播放" : "已暂停", _panelTag!);
    }
}
