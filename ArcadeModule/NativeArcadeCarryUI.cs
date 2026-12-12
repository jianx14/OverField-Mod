using System;
using System.Collections.Generic;
using Il2Cpp;
using Il2CppInutan;
using Il2CppTMPro;
using UnityEngine;

namespace ArcadeModule;

/// <summary>
/// A local, independently instantiated Home view containing only the native carry buttons.
/// All entry points must run on Unity's main thread. This never opens UIHomeSystem or a native room.
/// </summary>
internal sealed class NativeArcadeCarryUI : IDisposable
{
    private const string PrefabPath = "Assets/ResBundle/UI/UI_Root_Home/Processed/UI_Root_Home.prefab";
    private const string ContentPath = "Canvas/StateRoot/Rect";
    private const string PutPath = ContentPath + "/右下模块/放下按钮";
    private const string RecyclePath = ContentPath + "/右上模块/退出按钮";
    private const float ReferenceWidth = 1697f, ReferenceHeight = 960f, CircleDiameter = 160f;

    private readonly List<SavedActive> _hiddenMain = new();
    // Keep the managed-to-native callback bridges alive for as long as the cloned view.
    private Callback<Il2CppSystem.Object>? _putCallback, _recycleCallback;
    private Il2Cpp.Callback? _jumpPress, _jumpRelease;
    private Callback<Il2CppSystem.Object>? _dodgeCallback;
    private UIMainSystem? _jumpOwner;
    private bool _jumpPressed;
    internal bool JumpPressed => _jumpPressed;
    private UIResLoader? _loader;
    private UI_Home_ViewAPI? _view;
    private GameObject? _host, _clone;
    private RectTransform? _putRect, _recycleRect;
    private Action? _put, _recycle;
    private IntPtr _mainView;
    private bool _visible, _disposed, _invoking;
    private float _retryAt;
    private int _layoutWidth, _layoutHeight, _layoutPasses;

    internal bool Visible => _visible && _host != null && _host.activeInHierarchy;
    internal string LastError { get; private set; } = "";

    /// <summary>May be called every frame; callbacks are refreshed without adding listeners.</summary>
    public void Show(Action put, Action recycle)
    {
        if (_disposed) return;
        _put = put ?? throw new ArgumentNullException(nameof(put));
        _recycle = recycle ?? throw new ArgumentNullException(nameof(recycle));
        if (!_visible && Time.unscaledTime < _retryAt) return;
        var main = SingletonMonoUI<UIMainSystem>._Instance?.ViewAPI;
        if (main == null || !main.gameObject.scene.IsValid() || !main.gameObject.activeInHierarchy)
        {
            Hide();
            return;
        }
        NativeArcadeUI.SuppressCarryHall();
        if (_mainView != main.Pointer)
        {
            Hide();
            ReleaseClone();
        }
        if (_clone == null)
        {
            if (Time.unscaledTime < _retryAt) return;
            try
            {
                Create(main);
                LastError = "";
            }
            catch (Exception ex)
            {
                LastError = ex.ToString();
                Debug.LogError("[Arcade] Carry UI: " + LastError);
                ReleaseClone();
                _retryAt = Time.unscaledTime + 2f;
                return;
            }
        }
        if (!_visible)
        {
            CaptureMainTop(main);
            _visible = true;
            _host!.SetActive(true);
            _layoutPasses = 8;
            _layoutWidth = _layoutHeight = 0;
        }
        // Native main-UI refreshes may re-enable these containers while carrying.
        // Do not take another snapshot: Hide restores the values captured on entry.
        foreach (var entry in _hiddenMain)
            if (entry.Target != null && entry.Target.activeSelf) entry.Target.SetActive(false);
        if (Screen.width != _layoutWidth || Screen.height != _layoutHeight || _layoutPasses > 0)
        {
            try
            {
                Canvas.ForceUpdateCanvases();
                PlaceCircle(_putRect!, 1467f, 675f);
                PlaceCircle(_recycleRect!, 1338f, 847f);
                _layoutWidth = Screen.width;
                _layoutHeight = Screen.height;
                if (_layoutPasses > 0) _layoutPasses--;
                LastError = "";
            }
            catch (Exception ex)
            {
                // Leave the native layout intact and expose a useful integration diagnostic.
                LastError = ex.ToString();
                Hide();
                _retryAt = Time.unscaledTime + 2f;
                Debug.LogError("[Arcade] Carry UI layout: " + LastError);
            }
        }
    }

    /// <summary>Idempotent; restores precisely the activeSelf values saved on first Show.</summary>
    public void Hide()
    {
        ReleaseJump();
        _visible = false;
        if (_host != null && _host.activeSelf) _host.SetActive(false);
        foreach (var entry in _hiddenMain)
            if (entry.Target != null) entry.Target.SetActive(entry.Active);
        _hiddenMain.Clear();
        _layoutWidth = _layoutHeight = 0;
    }

    private void Create(UI_Main_ViewAPI main)
    {
        // In this build UIResLoader may instantiate immediately. Compare scene instances
        // before loading so a fresh loader-owned instance can be staged without leaving
        // a second, fully visible furniture HUD behind. Asset/shared instances stay read-only.
        var existing = new HashSet<IntPtr>();
        foreach (var v in UnityEngine.Object.FindObjectsOfType<UI_Home_ViewAPI>(true)) existing.Add(v.gameObject.Pointer);
        _loader = UIResLoader.Allocate();
        var resource = _loader.GetGameObject(PrefabPath);
        if (resource == null) throw new InvalidOperationException("Native Home resource is unavailable.");

        // Instantiate under an inactive parent so a fully populated furniture UI never flashes.
        _host = new GameObject("ModArcade_CarryUI");
        _host.SetActive(false);
        var hostRect = _host.AddComponent<RectTransform>();
        hostRect.SetParent(main.transform.parent, false);
        hostRect.anchorMin = Vector2.zero;
        hostRect.anchorMax = Vector2.one;
        hostRect.sizeDelta = Vector2.zero;
        hostRect.anchoredPosition = Vector2.zero;
        hostRect.localScale = Vector3.one;
        bool freshlyLoaded = resource.scene.IsValid() && !existing.Contains(resource.Pointer);
        if (freshlyLoaded)
        {
            resource.SetActive(false);
            resource.transform.SetParent(hostRect, false);
            _clone = resource;
        }
        else _clone = UnityEngine.Object.Instantiate(resource, hostRect, false);
        if (_clone == null || !_clone.scene.IsValid() || (!freshlyLoaded && _clone.Pointer == resource.Pointer))
            throw new InvalidOperationException("Native Home did not produce an owned scene instance.");
        _clone.name = "ModArcade_NativeCarryView";
        _clone.SetActive(false);
        _view = _clone.GetComponent<UI_Home_ViewAPI>();
        if (_view == null) throw new InvalidOperationException("Native Home view component is missing.");
        _view.OnInit();
        if (_view.Ctrl == null || !_view.Ctrl.transform.IsChildOf(_clone.transform))
            throw new InvalidOperationException("Native Home controller is not owned by the carry clone.");

        // Use the generated native setters: Home uses UGUI_ButtonEvent, not UI.Button.
        _putCallback = new Action<Il2CppSystem.Object>(_ => Invoke(false));
        _recycleCallback = new Action<Il2CppSystem.Object>(_ => Invoke(true));
        _view.Set_Putdown_Button(_putCallback, null);
        _view.Set_Close_Button(_recycleCallback, null);
        // Forward the real down/up events separately; preserve native hold semantics.
        var jump = Require(_clone.transform, ContentPath + "/右下模块/跳跃按钮/按钮").GetComponent<UGUI_ButtonEvent>();
        _jumpPress = new Action(PressJump);
        _jumpRelease = new Action(ReleaseJump);
        jump.PressVoid = _jumpPress;
        jump.ReleaseVoid = _jumpRelease;
        _dodgeCallback = new Action<Il2CppSystem.Object>(_ => UIMainSystem.Instance.OnDodgeButtonClick(null));
        _view.Set_Dodge_Button(_dodgeCallback, null);

        _view.Set_Main_Active(true);
        _view.Set_Putdown_Active(true);

        // Exact prefab paths are deliberate. No global name search or other Home instance
        // is touched; the Home canvas/scaler/raycaster and native button hierarchy survive.
        KeepOnly(_clone.transform, "Canvas", "Script");
        ActivatePath(_clone.transform, ContentPath);
        var content = Require(_clone.transform, ContentPath);
        KeepOnly(content, "右下模块", "右上模块");
        KeepOnly(Require(_clone.transform, ContentPath + "/右下模块"), "放下按钮", "跳跃按钮", "闪避按钮");
        KeepOnly(Require(_clone.transform, ContentPath + "/右上模块"), "退出按钮");
        var put = Require(_clone.transform, PutPath);
        var recycle = Require(_clone.transform, RecyclePath);
        ValidateButton(put);
        ValidateButton(recycle);
        SetLabel(put, "放下");
        SetLabel(recycle, "回收");

        _putRect = put.Cast<RectTransform>();
        _recycleRect = recycle.Cast<RectTransform>();
        // Do not run the panel's open/close lifecycle or register with UIMgr/UIHomeSystem.
        // In particular OnPanelReady would attach furniture/editor operations.
        _mainView = main.Pointer;
        _clone.SetActive(true); // Still hidden by _host until Show has captured Main state.
    }

    private void PressJump()
    {
        if (_disposed || !_visible || _jumpPressed) return;
        _jumpOwner = SingletonMonoUI<UIMainSystem>._Instance;
        if (_jumpOwner == null) return;
        _jumpPressed = true;
        _jumpOwner.OnJumpButtonPress(null);
    }
    private void ReleaseJump()
    {
        if (!_jumpPressed) return;
        _jumpPressed = false;
        var owner = _jumpOwner;
        _jumpOwner = null;
        try { owner?.OnJumpButtonRelease(null); }
        catch (Exception ex) { Debug.LogError("[Arcade] Jump release: " + ex); }
    }

    private void Invoke(bool recycle)
    {
        if (_disposed || !_visible || _invoking) return;
        _invoking = true;
        try { (recycle ? _recycle : _put)?.Invoke(); }
        catch (Exception ex) { Debug.LogError("[Arcade] Carry action: " + ex); }
        finally { _invoking = false; }
    }

    private void CaptureMainTop(UI_Main_ViewAPI main)
    {
        // Restrict this to the two top containers. Chat, channel/life/interaction bottom
        // bar, joystick, native jump and dodge remain owned by the original main UI.
        SaveAndHide(main.transform.Find("Canvas/Rect/左上模块"));
        SaveAndHide(main.transform.Find("Canvas/Rect/右上模块"));
    }

    private void SaveAndHide(Transform? target)
    {
        if (target == null) return;
        foreach (var entry in _hiddenMain)
            if (entry.Target != null && entry.Target.Pointer == target.gameObject.Pointer) return;
        _hiddenMain.Add(new SavedActive(target.gameObject, target.gameObject.activeSelf));
        target.gameObject.SetActive(false);
    }

    private static Transform Require(Transform root, string path) =>
        root.Find(path) ?? throw new InvalidOperationException("Native Home path is missing: " + path);

    private static void ActivatePath(Transform root, string path)
    {
        var node = Require(root, path);
        while (node.Pointer != root.Pointer)
        {
            node.gameObject.SetActive(true);
            node = node.parent;
        }
    }

    private static void KeepOnly(Transform parent, params string[] names)
    {
        for (var i = 0; i < parent.childCount; i++)
        {
            var child = parent.GetChild(i);
            child.gameObject.SetActive(Array.IndexOf(names, child.name) >= 0);
        }
    }

    private static void ValidateButton(Transform container)
    {
        var button = Require(container, "按钮").GetComponent<UGUI_ButtonEvent>();
        if (button == null)
            throw new InvalidOperationException("Native UGUI_ButtonEvent is missing: " + container.name);
        button.enabled = true;
        button.gameObject.SetActive(true);
    }

    private static void SetLabel(Transform container, string label)
    {
        var node = Require(container, "文字");
        var tmp = node.GetComponent<TMP_Text>();
        if (tmp != null) tmp.text = label;
        else
        {
            var text = node.GetComponent<UnityEngine.UI.Text>();
            if (text == null) throw new InvalidOperationException("Native button text is missing: " + container.name);
            text.text = label;
        }
    }

    private static void PlaceCircle(RectTransform button, float referenceX, float referenceY)
    {
        // The Image inside the native frame can be smaller than its layout container.
        // Measure the actual graphic, retaining the authored hierarchy and callbacks.
        var frameRoot = Require(button, "底框");
        var graphic = frameRoot.GetComponent<UnityEngine.UI.Image>() ?? frameRoot.GetComponentInChildren<UnityEngine.UI.Image>(true);
        var frame = graphic != null ? graphic.rectTransform : frameRoot.Cast<RectTransform>();
        var canvas = button.GetComponentInParent<Canvas>();
        if (canvas == null) throw new InvalidOperationException("Native carry canvas is missing.");
        var rootCanvas = canvas.rootCanvas;
        var camera = rootCanvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : rootCanvas.worldCamera;
        var center = frame.rect.center;
        var screenCenter = RectTransformUtility.WorldToScreenPoint(camera, frame.TransformPoint(new Vector3(center.x, center.y, 0)));
        var screenRight = RectTransformUtility.WorldToScreenPoint(camera, frame.TransformPoint(new Vector3(center.x + frame.rect.width * .5f, center.y, 0)));
        var diameter = Vector2.Distance(screenCenter, screenRight) * 2f;
        if (diameter < 1f) throw new InvalidOperationException("Native carry circle has no measurable size.");
        // These two authored frame sprites include different transparent margins.
        // Calibrated against the native carry screenshot: a 160px Image rect renders
        // a 114px put circle and a 96px recycle circle at the reference resolution.
        var paddingScale = button.name == "放下按钮" ? 1.4f : 1.6666667f;
        var targetDiameter = CircleDiameter * paddingScale * Mathf.Min(Screen.width / ReferenceWidth, Screen.height / ReferenceHeight);
        button.localScale *= targetDiameter / diameter;

        // Retain native anchors and pivot. Move the circle's visible frame center, rather
        // than assuming that the button container's pivot or rect matches its artwork.
        screenCenter = RectTransformUtility.WorldToScreenPoint(camera, frame.TransformPoint(new Vector3(center.x, center.y, 0)));
        var target = new Vector2(Screen.width * referenceX / ReferenceWidth,
            Screen.height * (1f - referenceY / ReferenceHeight));
        var parent = button.parent.Cast<RectTransform>();
        if (!RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, screenCenter, camera, out var oldWorld) ||
            !RectTransformUtility.ScreenPointToWorldPointInRectangle(parent, target, camera, out var newWorld))
            throw new InvalidOperationException("Native carry circle screen conversion failed.");
        button.position += newWorld - oldWorld;
    }

    private void ReleaseClone()
    {
        if (_host != null)
        {
            _host.SetActive(false);
            UnityEngine.Object.Destroy(_host);
        }
        _host = _clone = null;
        _view = null;
        _putRect = _recycleRect = null;
        _mainView = IntPtr.Zero;
        // Destroy is deferred to the end of the frame. Keeping these two bridges on the
        // instance also keeps any queued native event safe until the next Create/Dispose.
        _loader?.Recycle();
        _loader = null;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Hide();
        ReleaseClone();
        _put = _recycle = null;
    }

    private readonly struct SavedActive
    {
        internal readonly GameObject Target;
        internal readonly bool Active;
        internal SavedActive(GameObject target, bool active) { Target = target; Active = active; }
    }
}
