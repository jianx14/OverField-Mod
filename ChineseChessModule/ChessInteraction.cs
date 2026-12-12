using System;
using Il2Cpp;
using Il2CppInutan;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ChineseChessModule;

/// <summary>Uses the game's interaction button stack; never creates a custom overlay or moves the player.</summary>
internal sealed class ChessInteraction : IDisposable
{
    private const float HorizontalRange = 2.5f;
    private const float VerticalRange = 2f;
    private readonly GameObject _root;
    private readonly Action _callback;
    private readonly Action<string> _report;
    private readonly int _key;
    private readonly int _scene;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    // Keep both managed and IL2CPP delegates alive until this interaction is disposed.
    private readonly Action<Il2CppSystem.Object> _managedClick;
    private readonly Callback<Il2CppSystem.Object> _nativeClick;
    private UIMainDefine.InteractionButtonsData? _data;
    private bool _visible;
    private bool _enabled;
    private bool _disposed;
    private int _playerKey;
    private long _nextClick;
    private long _nextAttempt;
    private long _nextErrorReport;

    internal ChessInteraction(GameObject root, Action callback, Action<string> report)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _key = root.GetInstanceID();
        _scene = SceneManager.GetActiveScene().handle;
        _managedClick = OnClick;
        _nativeClick = DelegateSupport.ConvertDelegate<Callback<Il2CppSystem.Object>>(_managedClick)
            ?? throw new InvalidOperationException("无法创建原生下棋互动回调");
    }

    internal string Status => $"interaction_visible={_visible}, disposed={_disposed}, player={_playerKey}, range={HorizontalRange}/{VerticalRange}, cooldown_ms={Math.Max(0, _nextClick - Environment.TickCount64)}";

    internal void Update(bool enabled)
    {
        AssertThread();
        if (_disposed) return;
        _enabled = enabled;
        try
        {
            var player = mod.TipMsgCore.i?.mainplayer;
            var key = player == null ? 0 : player.GetInstanceID();
            if (_visible && (!enabled || !InRange() || key != _playerKey)) Close();
            if (enabled && !_visible && Environment.TickCount64 >= _nextAttempt && InRange())
            {
                // A new record per registration: native close may release its button list.
                _data = new UIMainDefine.InteractionButtonsData
                {
                    KeyID = _key,
                    KeyParameter = _root,
                    Priority = 0,
                    Buttons = new Il2CppSystem.Collections.Generic.List<UIMainDefine.InteractionButtonsData.ButtonProperty>()
                };
                _data.Buttons.Add(new UIMainDefine.InteractionButtonsData.ButtonProperty
                {
                    // Enum names were stripped in the IL2CPP wrapper; use the default type (icon needs runtime verification).
                    ButtonType = (UI_Main_Define.eInteractionType)0,
                    isMainButton = true,
                    isLongPress = false,
                    isLock = false,
                    ButtonText = "下棋",
                    OnClickCallback = _nativeClick,
                    OnClickParameter = _root
                });
                _playerKey = key;
                // Mark first so a partial native open is also closed on the next failure path.
                _visible = true;
                UIMainManager.OpenInteractionButtons(_data);
            }
        }
        catch (Exception ex)
        {
            _nextAttempt = Environment.TickCount64 + 2000;
            try { Close(); } catch { /* retain visible flag and retry close on a following frame */ }
            ReportError(ex);
        }
    }

    private bool InRange()
    {
        if (_disposed || !_enabled || _root == null || !_root.activeInHierarchy) return false;
        var scene = SceneManager.GetActiveScene();
        if (!scene.IsValid() || !scene.isLoaded || scene.handle != _scene || !_root.scene.isLoaded) return false;
        var player = mod.TipMsgCore.i?.mainplayer;
        if (player == null || !player.gameObject.activeInHierarchy || PlayerSystem.Instance == null) return false;
        var delta = player.transform.position - _root.transform.position;
        return float.IsFinite(delta.x) && float.IsFinite(delta.y) && float.IsFinite(delta.z) &&
            Math.Abs(delta.y) <= VerticalRange && delta.x * delta.x + delta.z * delta.z <= HorizontalRange * HorizontalRange;
    }

    private void OnClick(Il2CppSystem.Object parameter)
    {
        if (_disposed || Environment.CurrentManagedThreadId != _thread) return;
        try
        {
            var player = mod.TipMsgCore.i?.mainplayer;
            if (!_visible || !InRange() || player == null || player.GetInstanceID() != _playerKey)
            { Close(); return; }
            var now = Environment.TickCount64;
            if (now < _nextClick) return;
            _nextClick = now + 1500;
            var direction = _root.transform.position - player.transform.position;
            direction.y = 0;
            if (direction.sqrMagnitude > .0001f) player.SetRotation(Quaternion.LookRotation(direction, Vector3.up));
            _callback();
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private void Close()
    {
        if (!_visible) return;
        UIMainManager.CloseInteractionButtons(_key);
        _visible = false;
        _playerKey = 0;
        _data = null;
    }

    private void ReportError(Exception ex)
    {
        var now = Environment.TickCount64;
        if (now < _nextErrorReport) return;
        _nextErrorReport = now + 5000;
        _report("下棋互动失败：" + ex.GetBaseException().Message);
    }

    private void AssertThread()
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("下棋互动必须在创建它的 Unity 主线程调用");
    }

    public void Dispose()
    {
        AssertThread();
        if (_disposed) return;
        _disposed = true;
        try { Close(); }
        catch (Exception ex) { ReportError(ex); }
        GC.KeepAlive(_nativeClick);
        GC.KeepAlive(_managedClick);
    }
}
