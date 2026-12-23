using Il2Cpp;
using Il2CppInterop.Runtime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace ActionHotUpdateModule;

/// <summary>Offers one nearby advertised action through the game's main interaction button.</summary>
internal sealed class FollowInteraction : IDisposable
{
    private const float HorizontalRange = 2.5f;
    private const float VerticalRange = 2f;
    private const int ScanIntervalMs = 150;
    private readonly Func<long, bool> _canFollow;
    private readonly Action<long, string> _onFollow;
    private readonly Action<string> _report;
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private readonly Action<Il2CppSystem.Object> _managedClick;
    private readonly Callback<Il2CppSystem.Object> _nativeClick;
    private Registration? _registration;
    private bool _acceptClick;
    private bool _disposed;
    private long _nextScan;
    private long _nextClick;
    private long _nextErrorReport;

    private sealed record Registration(GameObject Token, int Key, UIMainDefine.InteractionButtonsData Data,
        ScenePlayer Local, ScenePlayer Target, int SceneHandle, string Scope);

    internal bool IsRegistered => _acceptClick;

    internal FollowInteraction(Func<long, bool> canFollow, Action<long, string> onFollow, Action<string> report)
    {
        _canFollow = canFollow ?? throw new ArgumentNullException(nameof(canFollow));
        _onFollow = onFollow ?? throw new ArgumentNullException(nameof(onFollow));
        _report = report ?? throw new ArgumentNullException(nameof(report));
        _managedClick = OnClick;
        _nativeClick = DelegateSupport.ConvertDelegate<Callback<Il2CppSystem.Object>>(_managedClick)
            ?? throw new InvalidOperationException("无法创建原生动作跟随回调");
    }

    internal void Update()
    {
        AssertThread();
        var now = Environment.TickCount64;
        if (_disposed || now < _nextScan) return;
        _nextScan = now + ScanIntervalMs;
        try
        {
            if (!ScenePlayers.TryGetLocal(out var local, out var scope))
            {
                Close();
                return;
            }

            var scene = SceneManager.GetActiveScene();
            var origin = local.Unit.transform.position;
            ScenePlayer? closest = null;
            float bestDistance = float.PositiveInfinity;
            foreach (var candidate in ScenePlayers.VisibleRemotes(local, _canFollow))
            {
                if (!WithinRange(origin, candidate.Unit.transform.position, out float distance))
                    continue;

                // Keep an eligible button stable when two dancers are close to each other.
                if (_acceptClick && _registration is { } current &&
                    Matches(current, local, candidate, scene.handle, scope)) return;
                if (distance > bestDistance || (distance == bestDistance && closest is { } best && candidate.Id > best.Id))
                    continue;
                closest = candidate;
                bestDistance = distance;
            }

            Close();
            if (closest is { } target) Open(local, target, scene.handle, scope);
        }
        catch (Exception ex)
        {
            _nextScan = now + 2000;
            try { Close(); } catch { /* Retry closing the native record on the next scan. */ }
            ReportError(ex);
        }
    }

    private void Open(ScenePlayer local, ScenePlayer target, int sceneHandle, string scope)
    {
        // A private Unity instance ID avoids colliding with native social interactions on the player object.
        // A fresh token also prevents a delayed click from an earlier native registration reaching a new target.
        var token = new GameObject("ActionFollowInteraction") { hideFlags = HideFlags.HideAndDontSave };
        try
        {
            var data = new UIMainDefine.InteractionButtonsData
            {
                KeyID = token.GetInstanceID(),
                KeyParameter = target.Unit.gameObject,
                Priority = 0,
                Buttons = new Il2CppSystem.Collections.Generic.List<UIMainDefine.InteractionButtonsData.ButtonProperty>()
            };
            data.Buttons.Add(new UIMainDefine.InteractionButtonsData.ButtonProperty
            {
                ButtonType = (UI_Main_Define.eInteractionType)0,
                isMainButton = true,
                isLongPress = false,
                isLock = false,
                ButtonText = "跟随动作",
                OnClickCallback = _nativeClick,
                OnClickParameter = token
            });
            // Keep the record if native opening fails partway so the catch path can close it.
            _registration = new Registration(token, data.KeyID, data, local, target, sceneHandle, scope);
            UIMainManager.OpenInteractionButtons(data);
            _acceptClick = true;
        }
        catch
        {
            if (_registration == null) UnityEngine.Object.Destroy(token);
            throw;
        }
    }

    private void OnClick(Il2CppSystem.Object parameter)
    {
        if (_disposed || Environment.CurrentManagedThreadId != _thread || !_acceptClick ||
            _registration is not { } registration || registration.Token == null || parameter == null ||
            parameter.Pointer != registration.Token.Pointer) return;
        try
        {
            if (!ScenePlayers.TryGetLocal(out var local, out var scope) ||
                !ScenePlayers.TryGetRemote(registration.Target.Id, out var target) ||
                !Matches(registration, local, target, SceneManager.GetActiveScene().handle, scope) ||
                !WithinRange(local.Unit.transform.position, target.Unit.transform.position, out _) || !_canFollow(target.Id))
            {
                Close();
                return;
            }

            long now = Environment.TickCount64;
            if (now < _nextClick) return;
            _nextClick = now + 400;
            _onFollow(target.Id, target.Name);
        }
        catch (Exception ex) { ReportError(ex); }
    }

    private static bool Matches(Registration registration, ScenePlayer local, ScenePlayer target, int sceneHandle, string scope) =>
        registration.Local.Id == local.Id && registration.Local.Unit == local.Unit && registration.Target.Id == target.Id &&
        registration.Target.Unit == target.Unit && registration.SceneHandle == sceneHandle && registration.Scope == scope;

    private static bool WithinRange(Vector3 a, Vector3 b, out float distance)
    {
        var delta = a - b;
        distance = delta.x * delta.x + delta.z * delta.z;
        return distance <= HorizontalRange * HorizontalRange && Math.Abs(delta.y) <= VerticalRange;
    }

    private void Close()
    {
        _acceptClick = false;
        if (_registration is not { } registration) return;
        UIMainManager.CloseInteractionButtons(registration.Key);
        _registration = null;
        if (registration.Token != null) UnityEngine.Object.Destroy(registration.Token);
    }

    private void ReportError(Exception ex)
    {
        var now = Environment.TickCount64;
        if (now < _nextErrorReport) return;
        _nextErrorReport = now + 5000;
        _report("动作跟随互动失败：" + ex.GetBaseException().Message);
    }

    private void AssertThread()
    {
        if (Environment.CurrentManagedThreadId != _thread)
            throw new InvalidOperationException("动作跟随互动必须在创建它的 Unity 主线程调用");
    }

    public void Dispose()
    {
        AssertThread();
        if (_disposed) return;
        _disposed = true;
        try { Close(); }
        catch (Exception ex) { ReportError(ex); }
        finally
        {
            if (_registration is { } abandoned && abandoned.Token != null) UnityEngine.Object.Destroy(abandoned.Token);
            _registration = null;
            GC.KeepAlive(_nativeClick);
            GC.KeepAlive(_managedClick);
        }
    }
}
