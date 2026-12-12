using System;
using Il2Cpp;
using Il2CppInutan;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace DrawGuessModule;

/// <summary>One game-native interaction registration per easel; Unity main thread only.</summary>
internal sealed class EaselInteraction : IDisposable
{
    private const float HorizontalRange = 2.5f, VerticalRange = 2f;
    private readonly GameObject _root;
    private readonly Action _callback;
    private readonly Action<string> _report;
    private readonly string _text;
    private readonly int _key, _scene;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    // Keep both delegates alive for the full native registration lifetime.
    private readonly Action<Il2CppSystem.Object> _managedClick;
    private readonly Callback<Il2CppSystem.Object> _nativeClick;
    private UIMainDefine.InteractionButtonsData? _data;
    private bool _enabled, _visible, _disposed;
    private int _playerKey;
    private long _nextClick, _nextAttempt, _nextErrorReport;

    internal EaselInteraction(GameObject root, string text, Action callback, Action<string> report)
    {
        _root = root ?? throw new ArgumentNullException(nameof(root));
        _text = text ?? throw new ArgumentNullException(nameof(text));
        _callback = callback ?? throw new ArgumentNullException(nameof(callback));
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _key = root.GetInstanceID();
        _scene = root.scene.handle;
        _managedClick = OnClick;
        _nativeClick = DelegateSupport.ConvertDelegate<Callback<Il2CppSystem.Object>>(_managedClick)
            ?? throw new InvalidOperationException("无法创建原生画架互动回调");
    }

    internal bool IsCurrentScene
    {
        get
        {
            var scene = SceneManager.GetActiveScene();
            return _root != null && scene.IsValid() && scene.isLoaded &&
                scene.handle == _scene && _root.scene.isLoaded;
        }
    }

    internal void SetEnabled(bool enabled)
    {
        AssertThread();
        if (_disposed) return;
        _enabled = enabled;
        if (!enabled) TryClose();
    }

    internal void Update()
    {
        AssertThread();
        if (_disposed) return;
        try
        {
            var player = mod.TipMsgCore.i?.mainplayer;
            var key = player == null ? 0 : player.GetInstanceID();
            if (_visible && (!InRange() || key != _playerKey)) Close();
            if (!_visible && Environment.TickCount64 >= _nextAttempt && InRange())
            {
                _data = new UIMainDefine.InteractionButtonsData
                {
                    KeyID = _key, KeyParameter = _root, Priority = 0,
                    Buttons = new Il2CppSystem.Collections.Generic.List<UIMainDefine.InteractionButtonsData.ButtonProperty>()
                };
                _data.Buttons.Add(new UIMainDefine.InteractionButtonsData.ButtonProperty
                {
                    ButtonType = (UI_Main_Define.eInteractionType)0,
                    isMainButton = true, isLongPress = false, isLock = false,
                    ButtonText = _text, OnClickCallback = _nativeClick, OnClickParameter = _root
                });
                _playerKey = key;
                _visible = true; // Also clean up a partially successful native open.
                UIMainManager.OpenInteractionButtons(_data);
            }
        }
        catch (Exception ex)
        {
            _nextAttempt = Environment.TickCount64 + 2000;
            TryClose();
            ReportError(ex);
        }
    }

    private bool InRange()
    {
        if (_disposed || !_enabled || !IsCurrentScene || !_root.activeInHierarchy) return false;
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

    private void TryClose()
    {
        try { Close(); }
        catch (Exception ex) { ReportError(ex); } // Keep the visible flag to retry next update.
    }

    private void ReportError(Exception ex)
    {
        var now = Environment.TickCount64;
        if (now < _nextErrorReport) return;
        _nextErrorReport = now + 5000;
        _report("画架互动失败：" + ex.GetBaseException().Message);
    }

    private void AssertThread()
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("画架互动必须在创建它的 Unity 主线程调用");
    }

    public void Dispose()
    {
        AssertThread();
        if (_disposed) return;
        _disposed = true;
        TryClose();
        GC.KeepAlive(_nativeClick);
        GC.KeepAlive(_managedClick);
    }
}
