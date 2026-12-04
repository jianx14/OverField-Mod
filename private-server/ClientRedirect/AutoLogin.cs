using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace OverField.PrivateServer;

// All game access stays on Melon's update; account authentication runs on the pool.
internal static class AutoLogin
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const int MaxRetries = 5;
    private const long RetryDelay = 1000, SdkTimeout = 3500;
    private static Func<string, Type?> _resolve = ResolveOptional;
    private static PropertyInfo _handler = null!, _main = null!, _init = null!, _uid = null!, _token = null!, _name = null!, _region = null!;
    private static PropertyInfo? _lastUid, _lastAccount, _loginType;
    private static MethodInfo _done = null!, _start = null!, _connect = null!, _setConnect = null!, _setLog = null!;
    private static Type _paramType = null!;
    private static Func<Task<LocalLoginResult>>? _client;
    private static Task<LocalLoginResult>? _pending;
    private static LocalLoginResult? _result;
    private static object? _ui;
    private static bool _applied, _entered, _entering, _direct, _blocked, _yieldFailed;
    private static long _readyAt, _nextRetry;
    private static int _retries;
    private static string? _channel;
    internal static string? DetectedChannel { get; private set; }
    internal static string? ProgressMessage => _client == null || _ui == null || _entered ? null :
        _blocked || _retries >= MaxRetries ? "登录暂未完成，请点击开始重试" :
        _pending != null || _result == null ? "正在验证私服账号…" :
        !_applied ? "正在准备渠道登录状态…" : "正在等待区服信息与游戏初始化…";
    internal static void Install(HarmonyLib.Harmony harmony, string endpoint, string accountFile, string? channel = null)
        => Install(harmony, () => new LocalLoginClient(endpoint, accountFile).LoginAsync(), ResolveOptional, channel);
    internal static void Install(HarmonyLib.Harmony harmony, Func<Task<LocalLoginResult>> authenticate, string? channel = null)
        => Install(harmony, authenticate, ResolveOptional, channel);
    internal static void Install(HarmonyLib.Harmony harmony, Func<Task<LocalLoginResult>> authenticate, Func<string, Type?> resolve, string? channel = null)
    {
        Stop();
        if (authenticate == null) throw new ArgumentNullException(nameof(authenticate));
        if (channel != null && channel != "taptap" && channel != "bilibili") throw new InvalidOperationException("Unsupported auto-login channel");
        _resolve = resolve; _channel = channel;
        Type Required(string n) => resolve(n) ?? throw new TypeLoadException(n);
        var sdk = Required("Il2Cpp.MainSDK"); var handler = Required("Il2Cpp.SDKHandler"); var ui = Required("Il2CppInutan.UILoginSystem");
        _handler = Property(handler, "Instance"); _main = Property(handler, "_mainSDK");
        _init = Property(sdk, "IsInit"); _uid = Property(sdk, "SDKUid"); _token = Property(sdk, "SDKToken"); _name = Property(sdk, "SDKUserName");
        _lastUid = handler.GetProperty("LastLoginSDKUID", Flags);
        _region = Property(ui, "RegionInfo"); _lastAccount = ui.GetProperty("LastLoginAccount", Flags); _loginType = ui.GetProperty("_currELoginType", Flags);
        _done = Method(ui, "OnSDKLoginDone"); _start = Method(ui, "OnStartGame", typeof(string));
        var network = Required("Il2CppInutan.NetworkSystem"); _paramType = Required("Il2Cpp.LoginParam");
        foreach (var n in new[] { "UID", "Token", "SuccessAction", "FailAction" }) Property(_paramType, n);
        _connect = Method(network, "ConnectAndLogin", _paramType);
        _setConnect = Method(network, "SetConnectInfo", typeof(string), typeof(ushort)); _setLog = Method(network, "SetLogConnectInfo", typeof(string), typeof(ushort));
        var yield = network.GetMethods(Flags).Single(m => m.Name == "LoginYield" && m.GetParameters().Length == 2);
        if (yield.ReturnType.IsValueType || yield.ReturnType == typeof(void)) throw new InvalidOperationException("LoginYield contract changed");
        var hooks = new List<(MethodInfo Target, MethodInfo Patch, bool Postfix)>();
        void Add(MethodInfo target, string patch, bool postfix = false) => hooks.Add((target, typeof(AutoLogin).GetMethod(patch, BindingFlags.Static | BindingFlags.NonPublic)!, postfix));
        Add(Method(handler, "LoginSDK"), nameof(Login)); Add(_start, nameof(Start)); Add(Method(ui, "OnReady"), nameof(Ready), true); Add(Method(ui, "Close"), nameof(Close));
        Add(Method(network, "Login", _paramType), nameof(NetworkLogin));
        hooks.Add((yield, typeof(AutoLogin).GetMethod(nameof(LoginYield), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(yield.ReturnType), false));
        // These unique handler bodies avoid the ICF-folded platform SDK stubs and abstract wrappers.
        foreach (var n in new[] { "UploadRoleInfo_CreateRole", "UploadRoleInfo_ChangeNickName", "UploadRoleInfo_LevelUp", "UploadRoleInfo_EnterGame", "OpenPCLauncher_bilibili", "SDKStartHeartbeat_bilibili" })
        {
            var m = handler.GetMethod(n, Flags, null, Type.EmptyTypes, null);
            if (m != null) Add(m, nameof(Suppress));
        }
        var window = handler.GetMethods(Flags).SingleOrDefault(m => m.Name == "SetSDKWindowsMode_bilibili" && m.GetParameters().Length == 1);
        if (window != null) Add(window, nameof(Suppress));
        foreach (var hook in hooks) NativeHookGuard.RequirePatchable(hook.Target);
        var installed = new List<(MethodInfo Target, MethodInfo Patch)>();
        try
        {
            foreach (var hook in hooks)
            {
                installed.Add((hook.Target, hook.Patch));
                MelonLogger.Msg("[PrivateServer] Installing login hook: " + hook.Target.DeclaringType?.FullName + "." + hook.Target.Name);
                var patch = new HarmonyMethod(hook.Patch);
                harmony.Patch(hook.Target, prefix: hook.Postfix ? null : patch, postfix: hook.Postfix ? patch : null);
            }
            _client = authenticate ?? throw new ArgumentNullException(nameof(authenticate));
        }
        catch { foreach (var hook in installed) harmony.Unpatch(hook.Target, hook.Patch); Stop(); throw; }
    }
    private static object? ActiveSdk()
    {
        var handler = _handler.GetValue(null) ?? throw new InvalidOperationException("SDK handler initializing");
        var sdk = _main.GetValue(handler);
        var type = sdk?.GetType().FullName;
        DetectedChannel = _channel ?? (type == "Il2Cpp.QuickSDK_cn_win" ? "taptap" : null);
        // IL2CPP's _mainSDK getter returns a declared MainSDK wrapper, even when
        // the native object is a QuickSDK. In direct mode the validated program
        // build supplies the channel; managed GetType() cannot disprove it.
        bool baseWrapper = type == "Il2Cpp.MainSDK" && _channel != null;
        if (DetectedChannel == null || type == "Il2Cpp.QuickSDK_Oversea_steam" ||
            (DetectedChannel == "taptap" && type != null && type != "Il2Cpp.QuickSDK_cn_win" && !baseWrapper))
            throw new NotSupportedException("Unsupported auto-login SDK/channel");
        return sdk;
    }
    private static bool Suppress() => _client == null;
    private static void ResetRetry() { _retries = 0; _nextRetry = 0; _blocked = false; }
    private static void Ready(object __instance)
    {
        if (!ReferenceEquals(_ui, __instance)) { _ui = __instance; _applied = _entered = false; _readyAt = Environment.TickCount64; ResetRetry(); }
        Begin();
    }
    private static void Close()
    {
        // A closed login screen cannot apply an old async result to a later screen.
        _ui = null; _pending = null; _result = null; _applied = _entered = false; ResetRetry();
    }
    private static bool Login() { ResetRetry(); Begin(); return false; }
    private static bool Start(object __instance)
    {
        if (_entering) return true;
        if (!ReferenceEquals(_ui, __instance)) Ready(__instance);
        ResetRetry(); _entered = false; Begin(); return false;
    }
    private static void Begin()
    {
        if (_client == null || _pending != null || _result != null || _blocked) return;
        try { ActiveSdk(); }
        catch (NotSupportedException) { DetectedChannel = null; _blocked = true; MelonLogger.Error("[PrivateServer] Auto-login blocked: unsupported SDK/channel."); return; }
        catch { _nextRetry = Environment.TickCount64 + RetryDelay; return; } // Handler singleton may appear after OnReady.
        _pending = Task.Run(_client);
        MelonLogger.Msg("[PrivateServer] Authenticating local account...");
    }
    private static void RefreshIdentity(object? sdk)
    {
        if (sdk != null)
        {
            if (_direct) _init.SetValue(sdk, true);
            _uid.SetValue(sdk, _result!.Uid); _token.SetValue(sdk, _result.GatewayToken); _name.SetValue(sdk, _result.UserName);
        }
        _lastUid?.SetValue(_handler.GetValue(null), _result!.Uid);
    }
    private static void AccountMode()
    {
        _lastAccount?.SetValue(_ui, _result!.Uid);
        if (_loginType != null) _loginType.SetValue(_ui, _loginType.PropertyType.IsEnum ? Enum.ToObject(_loginType.PropertyType, 0) : 0);
    }
    private static void PreparePlayer()
    {
        var type = _resolve("Il2CppInutan.PlayerSystem") ?? throw new TypeLoadException("PlayerSystem");
        var instance = type.GetProperty("Instance", Flags | BindingFlags.FlattenHierarchy)?.GetValue(null) ?? type.BaseType?.GetProperty("Instance", Flags)?.GetValue(null)
            ?? throw new InvalidOperationException("Player system unavailable");
        var players = Property(type, "PlayerEntities");
        if (players.GetValue(instance) != null) return;
        Method(type, "OnInit").Invoke(instance, null);
        if (players.GetValue(instance) == null) throw new InvalidOperationException("Player system initializing");
    }
    internal static void Tick()
    {
        if (_client == null || _ui == null || _blocked || _retries >= MaxRetries || Environment.TickCount64 < _nextRetry) return;
        try
        {
            Begin();
            if (_pending?.IsCompleted == true)
            {
                var task = _pending; _pending = null;
                try { _result = task.GetAwaiter().GetResult(); }
                catch { _blocked = true; throw; } // Account/network errors need an explicit user retry.
            }
            if (_result == null) return;
            var sdk = ActiveSdk();
            if (!_applied)
            {
                _direct = DetectedChannel == "bilibili" || sdk == null || _init.GetValue(sdk) is not true;
                if (_direct && DetectedChannel == "taptap" && Environment.TickCount64 - _readyAt < SdkTimeout) return;
                RefreshIdentity(sdk);
                var ui = _ui;
                if (_direct) AccountMode(); else _done.Invoke(ui, null);
                // Callback may close/recreate the login UI; never enter using that stale screen.
                if (!ReferenceEquals(_ui, ui)) return;
                _applied = true;
            }
            if (!_entered && _region.GetValue(_ui) != null)
            {
                RefreshIdentity(sdk); if (_direct) AccountMode(); PreparePlayer();
                _entering = true;
                try { _yieldFailed = false; _start.Invoke(_ui, new object[] { _result.Uid }); _entered = !_yieldFailed; }
                finally { _entering = false; }
            }
        }
        catch (Exception ex)
        {
            _retries++; _nextRetry = Environment.TickCount64 + RetryDelay;
            MelonLogger.Error("[PrivateServer] Auto-login recovery " + _retries + "/" + MaxRetries + " (" + (ex.InnerException ?? ex).GetType().Name + "). Click Start to retry if recovery stops.");
        }
    }
    private static void NetworkLogin(object? __0)
    {
        if (_result == null || __0 == null || _client == null) return;
        Property(_paramType, "UID").SetValue(__0, _result.Uid); Property(_paramType, "Token").SetValue(__0, _result.GatewayToken);
    }
    private static object? Member(object? target, string name) => target == null ? null : target.GetType().GetProperty(name, Flags)?.GetValue(target) ?? target.GetType().GetField(name, Flags)?.GetValue(target);
    // Closing the generic fixes __result's exact coroutine type for Harmony/IL2CPP.
    private static bool LoginYield<T>(object __instance, object? __0, object? __1, ref T? __result) where T : class
    {
        if (!_direct || !_applied || _result == null || _client == null) return true;
        try
        {
        var region = _ui == null ? null : _region.GetValue(_ui);
        var host = Convert.ToString(Member(region, "gate_tcp_ip"));
        var port = Convert.ToUInt16(Member(region, "gate_tcp_port") ?? 0);
        if (string.IsNullOrEmpty(host) || port == 0) throw new InvalidOperationException("Region gateway unavailable");
        _setConnect.Invoke(__instance, new object[] { host, port });
        _setLog.Invoke(__instance, new object[] { Convert.ToString(Member(region, "client_log_tcp_ip")) ?? "", Convert.ToUInt16(Member(region, "client_log_tcp_port") ?? 0) });
        var param = Activator.CreateInstance(_paramType)!;
        NetworkLogin(param);
        foreach (var (name, value) in new[] { ("CpsID", (object)""), ("SuccessAction", __0), ("FailAction", __1) })
            if (_paramType.GetProperty(name, Flags) is { CanWrite: true } p) p.SetValue(param, value);
        // Upstream SDKUtils.GetOs and Unity SystemInfo are optional channel metadata.
        // An unavailable platform helper must not abort an otherwise valid private login.
        if (_paramType.GetProperty("AccountOSType", Flags) is { CanWrite: true } os)
        {
            try
            {
                var getOs = _resolve("Il2Cpp.SDKUtils")?.GetMethod("GetOs", Flags, null, Type.EmptyTypes, null);
                if (getOs != null) os.SetValue(param, getOs.Invoke(null, null));
            }
            catch (Exception) { }
        }
        if (_paramType.GetProperty("DeviceUUID", Flags) is { CanWrite: true } device)
        {
            string uuid = "";
            try { uuid = Convert.ToString(_resolve("UnityEngine.SystemInfo")?.GetProperty("deviceUniqueIdentifier", Flags)?.GetValue(null)) ?? ""; }
            catch (Exception) { }
            device.SetValue(param, uuid);
        }
        __result = (T?)_connect.Invoke(__instance, new[] { param });
        return false;
        }
        catch (Exception error)
        {
            __result = null; _yieldFailed = true; _entered = false; _retries++; _nextRetry = Environment.TickCount64 + RetryDelay;
            MelonLogger.Error("[PrivateServer] Direct login recovery (" + (error.InnerException ?? error).GetType().Name + ").");
            return false; // Never fall back to publisher login with a private session.
        }
    }
    internal static void Stop() { _client = null; _ui = null; _pending = null; _result = null; _applied = _entered = _entering = _direct = false; DetectedChannel = null; ResetRetry(); }
    private static Type? ResolveOptional(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null);
    private static PropertyInfo Property(Type t, string n) => t.GetProperty(n, Flags) ?? throw new MissingMemberException(t.FullName, n);
    private static MethodInfo Method(Type t, string n, params Type[] args) => t.GetMethod(n, Flags, null, args, null) ?? throw new MissingMethodException(t.FullName, n);
}
