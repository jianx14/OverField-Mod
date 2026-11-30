using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace OverField.PrivateServer;

// All game object access stays on Melon's main-thread update. HTTP runs on the pool.
internal static class AutoLogin
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static PropertyInfo _handler = null!, _main = null!, _init = null!, _uid = null!, _token = null!, _name = null!, _region = null!;
    private static PropertyInfo? _lastUid;
    private static MethodInfo _done = null!, _start = null!, _logoutDone = null!;
    private static readonly Dictionary<Type, PropertyInfo> Owners = new();
    private static readonly HashSet<Type> Supported = new();
    // Exact r9 SDK names; helper types are allowed hooks, never evidence of the active channel.
    private static readonly string[] SdkNames = { "Il2Cpp.QuickSDK_cn_win", "Il2Cpp.QuickSDK_Oversea_steam", "Il2Cpp.QuickSDK", "Il2Cpp.BiliBiliSDK", "Il2Cpp.BiliBiliSDKImpl" };
    internal static string? DetectedChannel { get; private set; }
    private static Func<Task<LocalLoginResult>>? _client;
    private static Task<LocalLoginResult>? _pending;
    private static object? _ui;
    private static bool _applied, _entered, _entering;

    private static string? _channel;
    private static Type _sdkType = null!;
    internal static void Install(HarmonyLib.Harmony harmony, string endpoint, string accountFile, string? channel = null)
        => Install(harmony, () => new LocalLoginClient(endpoint, accountFile).LoginAsync(), ResolveOptional, channel);

    internal static void Install(HarmonyLib.Harmony harmony, Func<Task<LocalLoginResult>> authenticate, string? channel = null)
        => Install(harmony, authenticate, ResolveOptional, channel);

    // Resolver injection lets verification exercise genuinely absent channel types without SDK DLLs.
    internal static void Install(HarmonyLib.Harmony harmony, Func<Task<LocalLoginResult>> authenticate, Func<string, Type?> resolve, string? channel = null)
    {
        Stop();
        if (channel != null && channel != "taptap" && channel != "bilibili" && channel != "steam") throw new InvalidOperationException("Unsupported auto-login channel");
        _channel = channel;
        if (authenticate == null) throw new ArgumentNullException(nameof(authenticate));
        Type Required(string n) => resolve(n) ?? throw new TypeLoadException(n);
        var sdk = Required("Il2Cpp.MainSDK");
        _sdkType = sdk;
        var handler = Required("Il2Cpp.SDKHandler");
        var ui = Required("Il2CppInutan.UILoginSystem");
        _handler = Property(handler, "Instance", handler, false, true); _main = Property(handler, "_mainSDK", sdk);
        _init = Property(sdk, "IsInit", typeof(bool), true);
        _uid = Property(sdk, "SDKUid", typeof(string), true); _token = Property(sdk, "SDKToken", typeof(string), true); _name = Property(sdk, "SDKUserName", typeof(string), true);
        _region = Property(ui, "RegionInfo");
        _lastUid = handler.GetProperty("LastLoginSDKUID", Flags);
        if (_lastUid != null) _lastUid = Property(handler, "LastLoginSDKUID", typeof(string), true);
        _done = Method(ui, "OnSDKLoginDone"); _start = Method(ui, "OnStartGame", typeof(string));
        _logoutDone = Method(sdk, "OnLogoutDone");
        var hooks = new Dictionary<MethodInfo, (string Name, bool Postfix)>();
        void Add(MethodInfo m, string prefix, bool postfix = false) => hooks[m] = (prefix, postfix);
        Add(Method(handler, "LoginSDK"), nameof(Login));
        Add(_start, nameof(Start)); Add(Method(ui, "OnReady"), nameof(Ready), true); Add(Method(ui, "Close"), nameof(Close));
        // MainSDK declares native abstract methods behind non-abstract managed wrappers.
        // Only discover concrete channel types; the native-entry guard also rejects inherited abstracts.
        foreach (var type in SdkNames.Select(resolve).Where(t => t != null).Cast<Type>().Distinct())
        {
            if (type != sdk && sdk.IsAssignableFrom(type)) Supported.Add(type);
            foreach (var name in new[] { "LoginSDK", "UploadRoleInfo", "OpenUserCenter", "LogoutSDK" })
            {
                var methods = type.GetMethods(Flags).Where(m => m.Name == name && m.DeclaringType != sdk).ToArray();
                if (type == sdk && methods.Length == 0) throw new MissingMethodException(type.FullName, name);
                foreach (var m in methods)
                {
                    var p = m.GetParameters();
                    if (m.IsStatic || m.IsGenericMethod || m.ReturnType != typeof(void) ||
                        (name == "UploadRoleInfo" ? p.Length != 1 || p[0].ParameterType.FullName != "Il2Cpp.GameRoleInfo" : name != "LoginSDK" && p.Length != 0))
                        throw new InvalidOperationException("Auto-login SDK method contract changed");
                    // IL2CPP base/stripped SDK methods can have MethodInfo but a null native entry.
                    // These optional hooks must never reach Dobby with address zero.
                    if (!NativeHookGuard.CanPatch(m))
                    {
                        MelonLogger.Msg("[PrivateServer] Skipping unavailable native SDK target: " + m.DeclaringType?.FullName + "." + m.Name);
                        continue;
                    }
                    // Helper objects are not MainSDK instances: logout must clear the active SDK.
                    Add(m, name == "LoginSDK" ? nameof(Login) : name == "LogoutSDK" ? nameof(Logout) : nameof(Suppress));
                }
            }
            // r9 permits native initialization. Bypass a discovered coroutine only when its
            // owner and MoveNext contract can be verified; never require the TapTap iterator.
            if (type == sdk || !sdk.IsAssignableFrom(type)) continue;
            foreach (var iterator in type.GetNestedTypes(Flags).Where(t => t.Name.StartsWith("_Init_d__", StringComparison.Ordinal)))
            {
                var owner = Property(iterator, "__4__this", type);
                var move = iterator.GetMethod("MoveNext", Flags, null, Type.EmptyTypes, null);
                if (move == null || move.IsStatic || move.ReturnType != typeof(bool)) throw new InvalidOperationException("Auto-login init contract changed");
                if (!NativeHookGuard.CanPatch(move)) continue;
                Owners.Add(iterator, owner); Add(move, nameof(Initialize));
            }
        }
        if (Supported.Count == 0 && _channel == null) throw new InvalidOperationException("No supported auto-login SDK");
        // Validate every mandatory target before installing the first hook.
        foreach (var hook in hooks.Keys) NativeHookGuard.RequirePatchable(hook);
        var installed = new List<(MethodInfo Original, MethodInfo Patch)>();
        try
        {
            foreach (var hook in hooks)
            {
                var patch = typeof(AutoLogin).GetMethod(hook.Value.Name, BindingFlags.NonPublic | BindingFlags.Static)!;
                installed.Add((hook.Key, patch));
                var hm = new HarmonyMethod(typeof(AutoLogin), hook.Value.Name);
                MelonLogger.Msg("[PrivateServer] Installing login hook: " + hook.Key.DeclaringType?.FullName + "." + hook.Key.Name);
                harmony.Patch(hook.Key, prefix: hook.Value.Postfix ? null : hm, postfix: hook.Value.Postfix ? hm : null);
            }
            _client = authenticate;
        }
        catch
        {
            foreach (var hook in installed) harmony.Unpatch(hook.Original, hook.Patch);
            Stop();
            throw;
        }
        MelonLogger.Msg("[PrivateServer] Auto-login hooks installed; authentication requires a supported active SDK.");
    }
    private static object ActiveSdk()
    {
        var value = _main.GetValue(_handler.GetValue(null)) ?? throw new InvalidOperationException("SDK not ready");
        var type = value.GetType();
        if (!Supported.Contains(type) && !(type == _sdkType && _channel != null)) throw new InvalidOperationException("Unsupported auto-login SDK");
        if (_channel != null && ((type.FullName == "Il2Cpp.QuickSDK_Oversea_steam" && _channel != "steam") ||
            (type.FullName == "Il2Cpp.QuickSDK_cn_win" && _channel == "steam"))) throw new InvalidOperationException("SDK/channel mismatch");
        DetectedChannel = _channel ?? (type.FullName switch
        {
            "Il2Cpp.QuickSDK_cn_win" => "taptap",
            "Il2Cpp.QuickSDK_Oversea_steam" => "steam",
            _ => throw new InvalidOperationException("Channel identity required for generic SDK")
        });
        return value;
    }
    private static bool Initialize(object __instance, ref bool __result)
    {
        _init.SetValue(Owners[__instance.GetType()].GetValue(__instance), true);
        __result = false;
        return false;
    }
    private static bool Suppress() => false;
    private static bool Logout()
    {
        // Discard any in-flight result so logout can never apply stale credentials later.
        _pending = null; _applied = _entered = false;
        var sdk = ActiveSdk();
        _uid.SetValue(sdk, ""); _token.SetValue(sdk, ""); _name.SetValue(sdk, "");
        if (_lastUid != null) _lastUid.SetValue(_handler.GetValue(null), "");
        _logoutDone.Invoke(sdk, null);
        return false;
    }
    private static void Ready(object __instance)
    {
        _ui = __instance; _applied = false; _entered = false;
        Begin();
    }
    private static void Close() { _ui = null; }
    private static bool Login() { Begin(); return false; }
    private static bool Start(object __instance)
    {
        if (_entering) return true;
        _ui = __instance;
        if (!_applied) Begin();
        else _entered = false; // explicit retry of the game's gateway connection
        return false;
    }
    private static void Begin()
    {
        if (_client == null || _pending != null || _applied) return;
        try { ActiveSdk(); }
        catch { DetectedChannel = null; MelonLogger.Error("[PrivateServer] Auto-login blocked: unsupported or unavailable SDK contract."); return; }
        var authenticate = _client;
        _pending = Task.Run(authenticate);
        MelonLogger.Msg("[PrivateServer] Authenticating local account...");
    }
    internal static void Tick()
    {
        if (_client == null || _ui == null) return;
        try
        {
            if (_pending?.IsCompleted == true)
            {
                var task = _pending; _pending = null;
                var result = task.GetAwaiter().GetResult();
                var sdk = ActiveSdk();
                _init.SetValue(sdk, true);
                _uid.SetValue(sdk, result.Uid); _token.SetValue(sdk, result.GatewayToken); _name.SetValue(sdk, result.UserName);
                if (_lastUid != null) _lastUid.SetValue(_handler.GetValue(null), result.Uid);
                _applied = true;
                try { _done.Invoke(_ui, null); }
                catch { _applied = false; throw; }
                MelonLogger.Msg("[PrivateServer] Local account authenticated; waiting for region information.");
            }
            if (_applied && !_entered && _region.GetValue(_ui) != null)
            {
                var sdk = ActiveSdk();
                _entered = true; _entering = true;
                try { _start.Invoke(_ui, new object[] { (string?)_uid.GetValue(sdk) ?? throw new InvalidOperationException() }); }
                finally { _entering = false; }
            }
        }
        catch (Exception ex)
        {
            // SDK/network exceptions may contain request bodies; only log their type.
            MelonLogger.Error("[PrivateServer] Auto-login stopped (" + (ex.InnerException ?? ex).GetType().Name + "). Check server/account file, then click Start to retry.");
        }
    }
    internal static void Stop() { _client = null; _ui = null; _pending = null; _applied = _entered = _entering = false; DetectedChannel = null; Owners.Clear(); Supported.Clear(); }
    private static Type? ResolveOptional(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);
    private static PropertyInfo Property(Type t, string n, Type? value = null, bool write = false, bool isStatic = false)
    {
        var p = t.GetProperty(n, Flags) ?? throw new MissingMemberException(t.FullName, n);
        if (p.GetMethod == null || p.GetMethod.IsStatic != isStatic || p.GetIndexParameters().Length != 0 ||
            (value != null && p.PropertyType != value) || (write && (p.SetMethod == null || p.SetMethod.IsStatic != isStatic)))
            throw new InvalidOperationException("Auto-login property contract changed");
        return p;
    }
    private static MethodInfo Method(Type t, string n, params Type[] args)
    {
        var m = t.GetMethod(n, Flags, null, args, null) ?? throw new MissingMethodException(t.FullName, n);
        if (m.IsStatic || m.IsGenericMethod || m.ReturnType != typeof(void)) throw new InvalidOperationException("Auto-login method contract changed");
        return m;
    }
}
