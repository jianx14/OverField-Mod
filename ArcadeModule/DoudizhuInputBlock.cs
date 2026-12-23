using System;
using System.Collections;
using Il2Cpp;
using MelonLoader;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace ArcadeModule;

/// <summary>
/// Owns one native modal state and a full-screen uGUI raycast target. IMGUI remains
/// independent, so card selection still receives the original mouse events.
/// Call Sync before/after Runtime.Update and before/after drawing the table.
/// </summary>
internal sealed class DoudizhuInputBlock : IDisposable
{
    private readonly string _stateKey = "Arcade.Doudizhu." + Guid.NewGuid().ToString("N");
    private GameObject? _shield;
    private Image? _image;
    private Canvas? _canvas;
    private GraphicRaycaster? _raycaster;
    private UIStateProperty? _state;
    private bool _wanted, _blocked, _disposed, _nativeHeld, _savedCursor;
    private bool _oldCursorVisible;
    private CursorLockMode _oldCursorLock;
    private bool _releaseRunning;
    private int _releaseFrame;
    private string _error = "";

    public void Sync(bool expanded)
    {
        if (_disposed) return;
        _wanted = expanded;
        if (expanded)
        {
            if (!_blocked) Acquire();
            // Retry incomplete construction (e.g. opening during a scene transition).
            try { EnsureShield(); }
            catch (Exception ex) { RecordError("shield", ex); }
            EnsureNativeState();
            if (_shield != null) _shield.SetActive(true);
            // Native UI state normally controls this, but another system can write it
            // later in the frame. Keep the IMGUI hand usable while we own the modal.
            Cursor.lockState = CursorLockMode.None;
            Cursor.visible = true;
        }
        else RequestRelease();
    }

    private void Acquire()
    {
        _oldCursorLock = Cursor.lockState;
        _oldCursorVisible = Cursor.visible;
        _savedCursor = true;
        _blocked = true;
        try
        {
            EnsureShield();
            EnsureNativeState();
            var events = EventSystem.current;
            // Prevent keyboard submit from activating a previously selected game button.
            if (events != null && _shield != null) events.SetSelectedGameObject(_shield);
        }
        catch (Exception ex) { RecordError("acquire", ex); }
    }

    private void EnsureShield()
    {
        if (_shield != null && _image != null && _canvas != null && _raycaster != null) return;
        if (_shield != null) { _shield.SetActive(false); Object.Destroy(_shield); }
        _image = null; _canvas = null; _raycaster = null;
        _shield = new GameObject("Arcade_Doudizhu_InputShield");
        Object.DontDestroyOnLoad(_shield);
        _canvas = _shield.AddComponent<Canvas>();
        _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        _canvas.overrideSorting = true;
        // Canvas sorting orders are signed 16-bit values in Unity.
        _canvas.sortingOrder = short.MaxValue;
        _raycaster = _shield.AddComponent<GraphicRaycaster>();
        _raycaster.ignoreReversedGraphics = true;
        var surface = new GameObject("FullScreenRaycastTarget");
        surface.transform.SetParent(_shield.transform, false);
        var rect = surface.AddComponent<RectTransform>();
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        _image = surface.AddComponent<Image>();
        _image.color = new Color(0, 0, 0, 0);
        _image.raycastTarget = true;
        // Alpha-zero graphics must remain registered for raycasts.
        _image.canvasRenderer.cullTransparentMesh = false;
        var events = EventSystem.current;
        if (events != null) events.SetSelectedGameObject(_shield);
    }

    private void EnsureNativeState()
    {
        try
        {
            // A scene transition can clear the native dictionary. Reacquire only our
            // own key; never restore a stale snapshot of another UI's lock flags.
            if (UIStateManager.UIStateData == null) { _nativeHeld = false; return; }
            if (_nativeHeld && UIStateManager.UIStateData.ContainsKey(_stateKey)) return;
            _nativeHeld = false;
            _state ??= new UIStateProperty
            {
                ActiveMouse = true,
                CloseCamera = true,
                CloseCameraDelay = 0,
                BlockingCameraMouseWheel = true,
                BlockingShortcut = true,
                BlockingLeftJoystick = true,
                BlockingRightJoystick = true,
                CloseJoystickUI = true,
                PauseActive = true
            };
            UIStateManager.AddState(_stateKey, _state);
            _nativeHeld = true;
            UIStateManager.ForceUpdate();
        }
        catch (Exception ex) { RecordError("native modal", ex); }
    }

    private void RequestRelease()
    {
        if (!_blocked || _releaseRunning) return;
        _releaseFrame = Time.frameCount;
        _releaseRunning = true;
        // MelonLoader owns this coroutine, not the disposed Runtime/table. This is
        // essential when exit/unload happens inside an IMGUI mouse-up callback.
        try { MelonCoroutines.Start(ReleaseAfterGesture()); }
        catch (Exception ex)
        {
            _releaseRunning = false;
            RecordError("release coroutine", ex);
            ReleaseNow();
        }
    }

    private IEnumerator ReleaseAfterGesture()
    {
        int quietFrame = -1;
        while (_blocked && !_wanted)
        {
            yield return null;
            if (_wanted) break;
            bool held = Input.anyKey;
            for (int button = 0; button < 3; button++)
                held |= Input.GetMouseButton(button) || Input.GetMouseButtonUp(button);
            if (held || Time.frameCount <= _releaseFrame) quietFrame = -1;
            else if (quietFrame < 0) quietFrame = Time.frameCount;
            // Preserve an entire quiet frame, including EventSystem.Update, before
            // removing the shield. Closing mouse-down, mouse-up and submit cannot leak.
            else if (Time.frameCount > quietFrame) break;
        }
        _releaseRunning = false;
        if (!_wanted) ReleaseNow();
    }

    private void ReleaseNow()
    {
        bool cursorStillOwned = Cursor.visible && Cursor.lockState == CursorLockMode.None;
        try
        {
            if (_nativeHeld)
            {
                UIStateManager.TryRemoveState(_stateKey);
                // The live native removal can leave our registration in the table.
                // This key belongs exclusively to this owner; never clear other UI locks.
                UIStateManager.UIStateData?.Remove(_stateKey);
                _nativeHeld = false;
                UIStateManager.ForceUpdate();
            }
        }
        catch (Exception ex) { RecordError("release native modal", ex); }
        var events = EventSystem.current;
        if (events != null && _shield != null && events.currentSelectedGameObject == _shield)
            events.SetSelectedGameObject(null);
        if (_shield != null)
        {
            _shield.SetActive(false);
            Object.Destroy(_shield);
        }
        _shield = null; _image = null; _canvas = null; _raycaster = null;
        _blocked = false;
        if (_savedCursor)
        {
            _savedCursor = false;
            // Native recomputation respects any modal opened while the table was up.
            // Restore our cursor snapshot only when no remaining native modal owns it
            // and the current state is still the value written by this class.
            bool otherModal = false;
            try { otherModal = UIStateManager.GetState()?.ActiveMouse == true; }
            catch { }
            if (!otherModal && cursorStillOwned)
            {
                Cursor.lockState = _oldCursorLock;
                Cursor.visible = _oldCursorVisible;
            }
        }
        _state = null;
    }

    public object Diagnostics()
    {
        bool ownsNativeKey = false;
        try { ownsNativeKey = UIStateManager.UIStateData?.ContainsKey(_stateKey) == true; }
        catch { }
        string topRaycastObject = "", raycastError = "";
        bool topRaycastIsShield = false;
        try
        {
            var events = EventSystem.current;
            if (events != null)
            {
                var pointer = new PointerEventData(events) { position = Input.mousePosition };
                var hits = new Il2CppSystem.Collections.Generic.List<RaycastResult>();
                events.RaycastAll(pointer, hits);
                if (hits.Count > 0 && hits[0].gameObject != null)
                {
                    var hit = hits[0].gameObject;
                    topRaycastObject = hit.name;
                    topRaycastIsShield = _shield != null && (hit == _shield || hit.transform.IsChildOf(_shield.transform));
                }
            }
        }
        catch (Exception ex) { raycastError = ex.Message; }
        return new
        {
            expanded = _wanted, blocked = _blocked, disposed = _disposed,
            releasePending = _releaseRunning, nativeModalHeld = _nativeHeld,
            ownsNativeKey, stateKey = _stateKey,
            raycastShield = _shield != null && _shield.activeInHierarchy && _image != null && _image.raycastTarget,
            raycaster = _raycaster != null && _raycaster.enabled,
            sortingOrder = _canvas != null ? _canvas.sortingOrder : 0,
            cursorVisible = Cursor.visible, cursorLock = Cursor.lockState.ToString(),
            topRaycastObject, topRaycastIsShield, raycastError,
            error = _error
        };
    }

    private void RecordError(string operation, Exception ex)
    {
        _error = operation + ": " + ex.Message;
        Debug.LogWarning("[Arcade] Doudizhu input " + _error);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _wanted = false;
        RequestRelease();
    }
}
