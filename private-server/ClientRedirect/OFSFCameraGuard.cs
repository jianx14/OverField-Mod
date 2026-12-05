using System.Reflection;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes;
using MelonLoader;

namespace OverField.PrivateServer;

// Diagnostics only: native capture, save, failure and close behavior are never replaced.
internal static class OFSFCameraGuard
{
    private const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static readonly CameraTraceState Trace = new(() => Environment.TickCount64, text => MelonLogger.Warning("[PrivateServer] Camera " + text));
    private static PropertyInfo? _owner, _state, _capturing;
    private static bool _installed;

    internal static void Install(HarmonyLib.Harmony harmony, string gameRoot)
    {
        OFSFCameraSave.SetGameRoot(gameRoot);
        if (_installed) return;
        var patched = new List<MethodInfo>();
        string stage = "type-resolution";
        try
        {
            // Resolve types and metadata only; never evaluate a game singleton/Instance at startup.
            var assembly = AppDomain.CurrentDomain.GetAssemblies().Single(a => a.GetName().Name == "Assembly-CSharp");
            var camera = assembly.GetType("Il2Cpp.UI_Camera_ViewCtrl", true)!;
            var iterator = assembly.GetType("Il2Cpp.UI_Camera_ViewCtrl+_DelaySave_d__44", true)!;
            var ready = RequireMethod(camera, "OnReadyCapture", "System.Void");
            var capture = RequireMethod(camera, "OnCapture", "System.Void");
            var next = RequireMethod(iterator, "MoveNext", "System.Boolean");
            var disable = RequireMethod(camera, "OnDisable", "System.Void");
            var destroy = RequireMethod(camera, "OnDestroy", "System.Void");
            RequireMethod(camera, "DelaySave", "Il2CppSystem.Collections.IEnumerator");
            _owner = RequireProperty(iterator, "__4__this", camera.FullName!);
            _state = RequireProperty(iterator, "__1__state", "System.Int32");
            _capturing = RequireProperty(camera, "_IsCapturing", "System.Boolean");
            stage = "save-type-resolution";
            var firstpass = Assembly.Load("Assembly-CSharp-firstpass");
            var save = OFSFCameraSave.RequireSaveMethod(firstpass.GetType("Il2Cpp.ES3", true)!);
            var hooks = new[] { ready, capture, next, disable, destroy, save };
            foreach (var method in hooks)
            {
                stage = "native-entry-" + method.Name;
                NativeHookGuard.RequirePatchable(method);
            }
            // These are generated field accessors (NativeFieldInfoPtr), not detour targets.
            // Their signatures were checked above; asking for NativeMethodInfoPtr rejects valid fields.
            stage = "patch-save";
            patched.Add(save);
            harmony.Patch(save, prefix: new HarmonyMethod(typeof(OFSFCameraSave).GetMethod(nameof(OFSFCameraSave.Redirect), All)!));
            stage = "patch-camera";
            Patch(ready, nameof(Ready), null);
            Patch(capture, nameof(Capture), null);
            Patch(next, nameof(BeforeNext), nameof(AfterNext));
            Patch(disable, nameof(Closed), null);
            Patch(destroy, nameof(Closed), null);
            _installed = true;
            Trace.Enabled = true;
            MelonLogger.Msg("[PrivateServer] Camera save fallback installed; native PNG save/close behavior preserved.");
            void Patch(MethodInfo target, string prefix, string? postfix)
            {
                patched.Add(target);
                harmony.Patch(target, prefix: Hook(prefix), postfix: postfix == null ? null : Hook(postfix), finalizer: Hook(nameof(Failed)));
            }
        }
        catch (Exception error)
        {
            foreach (var method in patched) { try { harmony.Unpatch(method, HarmonyPatchType.All, harmony.Id); } catch { } }
            Trace.Stop();
            MelonLogger.Warning("[PrivateServer] Camera save fallback unavailable stage=" + stage + " type=" + Unwrap(error).GetType().Name + ".");
        }
    }

    internal static bool Matches(MethodInfo? method, Type declaring, string result) => method != null &&
        method.DeclaringType == declaring && !method.IsStatic && !method.IsAbstract && !method.ContainsGenericParameters &&
        method.ReturnType.FullName == result && method.GetParameters().Length == 0 && typeof(Il2CppObjectBase).IsAssignableFrom(declaring);

    private static MethodInfo RequireMethod(Type type, string name, string result)
    {
        var method = type.GetMethod(name, All, null, Type.EmptyTypes, null);
        if (!Matches(method, type, result)) throw new MissingMethodException();
        return method!;
    }

    private static PropertyInfo RequireProperty(Type type, string name, string result)
    {
        var property = type.GetProperty(name, All);
        if (property == null || property.PropertyType.FullName != result || property.GetIndexParameters().Length != 0 ||
            !Matches(property.GetGetMethod(true), type, result)) throw new MissingMemberException();
        return property;
    }

    private static HarmonyMethod Hook(string name) => new(typeof(OFSFCameraGuard).GetMethod(name, All)!);
    private static long Id(object? value) => value is Il2CppObjectBase native ? native.Pointer.ToInt64() : 0;
    private static Exception Unwrap(Exception ex) => ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
    private static void Observe(Action action)
    {
        try { action(); }
        catch (Exception ex) { Trace.ReadFailure(Unwrap(ex).GetType().Name); }
    }
    private static bool Ready(object __instance)
    {
        bool allow = true;
        Observe(() =>
        {
            if (_capturing?.GetValue(__instance) is false)
            {
                allow = OFSFCameraSave.Prepare();
                if (allow) Trace.Begin(Id(__instance));
            }
        });
        return allow;
    }
    private static void Capture(object __instance) => Observe(() => Trace.Phase(Id(__instance), "capture"));
    private static void BeforeNext(object __instance)
    {
        OFSFCameraSave.Enter();
        Observe(() => Trace.Step(Id(_owner!.GetValue(__instance)), Id(__instance), (int)_state!.GetValue(__instance)!));
    }
    private static void AfterNext(object __instance, bool __result) => Observe(() =>
    {
        var owner = _owner!.GetValue(__instance);
        Trace.After(Id(owner), Id(__instance), (int)_state!.GetValue(__instance)!, __result);
    });
    private static void Closed(object __instance) => Observe(() => Trace.End(Id(__instance), "closed"));
    // Preserve the exact original exception: no fabricated photo success or swallowed failure.
    private static Exception? Failed(object __instance, Exception? __exception)
    {
        if (_owner?.DeclaringType?.IsInstanceOfType(__instance) == true) OFSFCameraSave.Leave();
        if (__exception != null) Observe(() =>
        {
            var owner = _owner?.DeclaringType?.IsInstanceOfType(__instance) == true ? _owner.GetValue(__instance) : __instance;
            Trace.Failure(Id(owner), Unwrap(__exception).GetType().Name);
        });
        return __exception;
    }
    internal static void Tick() => Observe(Trace.Tick);
    internal static void Stop() => Trace.Stop();
}

// Pure managed state: Tick never touches IL2CPP objects, properties, cameras, clocks or UI.
internal sealed class CameraTraceState
{
    private readonly Func<long> _clock;
    private readonly Action<string> _log;
    private long _owner, _iterator, _started;
    private string _phase = "idle";
    private bool _warned, _readFailed;
    private int _phaseLogs;
    internal bool Enabled { get; set; }
    internal CameraTraceState(Func<long> clock, Action<string> log) { _clock = clock; _log = log; }
    internal void Begin(long owner)
    {
        if (!Enabled || owner == 0) return;
        if (_owner != 0) Emit("superseded");
        _owner = owner; _iterator = 0; _started = _clock(); _warned = _readFailed = false; _phaseLogs = 0; _phase = "ready"; Emit(_phase);
    }
    internal void Phase(long owner, string phase)
    {
        if (!Enabled || owner == 0 || owner != _owner || phase == _phase) return;
        _phase = phase;
        if (_phaseLogs++ < 24) Emit(phase); // Bound repeated IFix iterator transitions without hiding deadline phase.
    }
    internal void Step(long owner, long iterator, int state)
    {
        if (owner == 0 || owner != _owner || iterator == 0 || !Enabled) return;
        if (_iterator != 0 && _iterator != iterator) return;
        _iterator = iterator; Phase(owner, "before-state=" + state);
    }
    internal void After(long owner, long iterator, int state, bool more)
    {
        if (owner != _owner || iterator != _iterator || owner == 0 || !Enabled) return;
        if (!more) End(owner, "iterator-ended"); else Phase(owner, "yield-state=" + state);
    }
    internal void End(long owner, string reason)
    {
        if (!Enabled || owner == 0 || owner != _owner) return;
        Emit(reason); _owner = _iterator = 0; _phase = "idle";
    }
    internal void Failure(long owner, string type)
    {
        if (!Enabled || _owner == 0 || owner != _owner) return;
        Emit("exception-type=" + type); End(_owner, "failed");
    }
    internal void ReadFailure(string type)
    {
        if (!Enabled || _readFailed) return;
        _readFailed = true; Emit("observation-unavailable-type=" + type);
    }
    internal void Tick()
    {
        if (!Enabled || _owner == 0 || _warned || _clock() - _started < 30000) return;
        _warned = true; Emit("deadline phase=" + _phase);
    }
    internal void Stop() { Enabled = false; _owner = _iterator = 0; _phase = "idle"; }
    private void Emit(string text) { try { _log(text); } catch { /* Diagnostics cannot interrupt the native flow. */ } }
}
