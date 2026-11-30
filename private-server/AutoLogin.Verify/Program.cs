using System.Reflection;
using Mono.Cecil;
using OverField.PrivateServer;

internal static class Program
{
    static int passed, failed;
    internal static readonly int MainThread = Environment.CurrentManagedThreadId;
    static readonly BindingFlags StaticPrivate = BindingFlags.Static | BindingFlags.NonPublic;
    static void Check(bool ok, string label)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
        if (ok) passed++; else failed++;
    }
    static int Main(string[] args)
    {
        if (args.Contains("--sdk-contracts"))
        {
            using var a = AssemblyDefinition.ReadAssembly(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../libs/Assembly-CSharp.dll")));
            foreach (var t in a.MainModule.Types.Where(t => t.Namespace == "Il2Cpp" && (t.Name.StartsWith("QuickSDK") || t.Name.StartsWith("BiliBili") || t.Name == "MainSDK" || t.BaseType?.FullName == "Il2Cpp.MainSDK")))
            {
                Console.WriteLine(t.FullName + " : " + t.BaseType);
                foreach (var m in t.Methods.Where(m => new[] { "Init", "LoginSDK", "UploadRoleInfo", "OpenUserCenter", "LogoutSDK" }.Contains(m.Name))) Console.WriteLine(m.FullName);
                foreach (var n in t.NestedTypes) { Console.WriteLine(n.FullName); foreach (var p in n.Properties) Console.WriteLine(p.FullName); }
            }
            return 0;
        }
        try { Metadata(args.Length > 0 ? args[0] : Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../libs/Assembly-CSharp.dll"))); }
        catch (Exception e) { Check(false, "metadata inspection: " + e); }
        try { GuardedHooks(); Channels(); Behavior(); }
        catch (Exception e) { Check(false, "behavior test exception: " + e); }
        Console.WriteLine($"RESULT {passed} passed, {failed} failed");
        return failed == 0 ? 0 : 1;
    }
    static void Metadata(string path)
    {
        using var assembly = AssemblyDefinition.ReadAssembly(path);
        Console.WriteLine("METADATA " + Path.GetFullPath(path));
        TypeDefinition Type(string name) => assembly.MainModule.GetType(name) ?? throw new Exception("Missing type " + name);
        PropertyDefinition Prop(TypeDefinition type, string name, bool write = false, string? valueType = null)
        {
            var p = type.Properties.FirstOrDefault(p => p.Name == name);
            Check(p?.GetMethod != null && (!write || p.SetMethod != null) && (valueType == null || p.PropertyType.FullName == valueType), $"metadata {type.FullName}.{name} readable{(write ? "/writable" : "")} type={p?.PropertyType.FullName}");
            return p!;
        }
        void Method(TypeDefinition type, string name, string returns, params string[] parameters)
        {
            var found = type.Methods.Where(m => m.Name == name && m.Parameters.Select(p => p.ParameterType.FullName).SequenceEqual(parameters)).ToArray();
            Check(found.Length == 1 && found[0].ReturnType.FullName == returns, $"metadata {type.FullName}.{name}({string.Join(",", parameters)}) -> {returns}");
        }
        var sdk = Type("Il2Cpp.MainSDK");
        foreach (var name in new[] { "LoginSDK", "LogoutSDK", "OpenUserCenter", "UploadRoleInfo" })
        {
            var wrapper = sdk.Methods.Single(m => m.Name == name);
            Check(!wrapper.IsAbstract && wrapper.HasBody && wrapper.Body.Instructions.Any(i =>
                i.Operand is FieldReference f && f.Name.Contains("NativeMethodInfoPtr_" + name + "_") && f.Name.Contains("_Abstract_")),
                "metadata native abstract declaration hidden by managed wrapper: " + name);
        }
        Prop(sdk, "IsInit", true, "System.Boolean");
        foreach (var name in new[] { "SDKUid", "SDKToken", "SDKUserName" }) Prop(sdk, name, true, "System.String");
        Method(sdk, "OnLogoutDone", "System.Void");
        var handler = Type("Il2Cpp.SDKHandler");
        var instance = Prop(handler, "Instance");
        Check(instance?.GetMethod?.IsStatic == true, "metadata SDKHandler.Instance static getter");
        Prop(handler, "_mainSDK", valueType: "Il2Cpp.MainSDK");
        Method(handler, "LoginSDK", "System.Void");
        var ui = Type("Il2CppInutan.UILoginSystem");
        Prop(ui, "RegionInfo");
        foreach (var name in new[] { "OnReady", "Close", "OnSDKLoginDone" }) Method(ui, name, "System.Void");
        Method(ui, "OnStartGame", "System.Void", "System.String");
        var quick = Type("Il2Cpp.QuickSDK_cn_win");
        var iterator = quick.NestedTypes.SingleOrDefault(t => t.Name == "_Init_d__2");
        Check(iterator != null, "metadata QuickSDK_cn_win nested _Init_d__2");
        if (iterator != null)
        {
            Prop(iterator, "__4__this", valueType: quick.FullName);
            Method(iterator, "MoveNext", "System.Boolean");
        }
        Type("Il2Cpp.GameRoleInfo");
        Method(quick, "UploadRoleInfo", "System.Void", "Il2Cpp.GameRoleInfo");
        foreach (var name in new[] { "OpenUserCenter", "LogoutSDK" }) Method(quick, name, "System.Void");
        // Reflection on QuickSDK also needs to see MainSDK's setters and callback.
        Check(quick.BaseType.FullName == sdk.FullName, "metadata QuickSDK_cn_win inherits MainSDK");
    }
    static void GuardedHooks()
    {
        var harmony = new HarmonyLib.Harmony();
        HarmonyLib.Harmony.Hooks.Clear();
        NativeHookGuard.Available = m => m.Name != "OpenUserCenter";
        try
        {
            AutoLogin.Install(harmony, () => Task.FromResult(new LocalLoginResult("u", "n", "t")), "taptap");
            Check(!HarmonyLib.Harmony.Hooks.Keys.Any(k => k.EndsWith(".OpenUserCenter")), "unavailable optional SDK entry never reaches Harmony");
            Check(!HarmonyLib.Harmony.Hooks.Keys.Any(k => k.StartsWith("Il2Cpp.MainSDK.")), "native abstract MainSDK wrappers not selected");
            AutoLogin.Stop();
            HarmonyLib.Harmony.Hooks.Clear();
            NativeHookGuard.Available = m => m.Name != "OnStartGame";
            bool refused = false;
            try { AutoLogin.Install(harmony, () => Task.FromResult(new LocalLoginResult("u", "n", "t")), "taptap"); }
            catch (InvalidOperationException) { refused = true; }
            Check(refused && HarmonyLib.Harmony.Hooks.Count == 0, "unavailable mandatory entry stops install before any Harmony patch");
        }
        finally { NativeHookGuard.Available = _ => true; AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear(); }
    }
    static void Reset()
    {
        AutoLogin.Stop();
        HarmonyLib.Harmony.Hooks.Clear();
        foreach (var name in new[] { "_pending", "_ui" }) typeof(AutoLogin).GetField(name, StaticPrivate)!.SetValue(null, null);
        foreach (var name in new[] { "_applied", "_entered", "_entering" }) typeof(AutoLogin).GetField(name, StaticPrivate)!.SetValue(null, false);
        LocalLoginClient.Reset();
        MelonLoader.MelonLogger.Messages.Clear();
        Il2Cpp.SDKHandler.Current = new();
        GameThread.Accesses.Clear();
        AutoLogin.Install(new HarmonyLib.Harmony(), "http://localhost", "unused-test-account.json");
    }
    static void WaitPending()
    {
        if (!SpinWait.SpinUntil(() => ((Task?)typeof(AutoLogin).GetField("_pending", StaticPrivate)!.GetValue(null))?.IsCompleted == true, 5000)) throw new TimeoutException("Login task did not settle");
    }
    static void WaitCalls(int count)
    {
        if (!SpinWait.SpinUntil(() => LocalLoginClient.Calls == count, 5000)) throw new TimeoutException("Login did not begin");
    }
    static Type? Resolve(string name) => typeof(Program).Assembly.GetType(name);
    static void Channels()
    {
        foreach (var (sdk, channel) in new (Il2Cpp.MainSDK, string)[] {
            (new Il2Cpp.QuickSDK_cn_win(), "taptap"), (new Il2Cpp.QuickSDK(), "bilibili"),
            (new Il2Cpp.QuickSDK_Oversea_steam(), "steam") })
        {
            Reset();
            AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear();
            Il2Cpp.SDKHandler.Current.sdk = sdk;
            // Exclude both TapTap SDK and iterator for every non-TapTap case.
            Type? ChannelResolver(string n) => channel != "taptap" && n.StartsWith("Il2Cpp.QuickSDK_cn_win") ? null : Resolve(n);
            AutoLogin.Install(new HarmonyLib.Harmony(), () => new LocalLoginClient("unused", "unused").LoginAsync(), ChannelResolver, channel);
            if (sdk is Il2Cpp.ChannelSDK other) { other.Init(); other.LoginSDK(); other.UploadRoleInfo(new()); other.OpenUserCenter(); }
            else { var tap = (Il2Cpp.QuickSDK_cn_win)sdk; var iterator = new Il2Cpp.QuickSDK_cn_win._Init_d__2 { __4__this = tap }; Check(!iterator.MoveNext(), "TapTap init coroutine bypass"); tap.LoginSDK(); tap.UploadRoleInfo(new()); tap.OpenUserCenter(); }
            WaitCalls(1);
            var ui = new Il2CppInutan.UILoginSystem { RegionInfo = new() }; ui.OnReady();
            LocalLoginClient.Complete(new("fixture-user", "fixture-name", "fixture-ticket")); WaitPending(); AutoLogin.Tick();
            Check(AutoLogin.DetectedChannel == channel && sdk.IsInit && ui.DoneCalls == 1 && ui.GatewayCalls == 1, $"{sdk.GetType().Name} init/login channel={channel}, callback and gateway");
            Check(Il2Cpp.SDKHandler.Current.LastLoginSDKUID == "fixture-user", "LastLoginSDKUID applied");
            if (sdk is Il2Cpp.ChannelSDK native)
            {
                native.LogoutSDK();
                Check(native.NativeCalls == 0 && native.InitCalls == 1, $"{sdk.GetType().Name} native init allowed, login/role/usercenter/logout suppressed without TapTap SDK");
            }
            else { var tap = (Il2Cpp.QuickSDK_cn_win)sdk; tap.LogoutSDK(); Check(tap.NativeCalls == 0, "TapTap native hooks suppressed"); }
            Check(sdk.LogoutCalls == 1 && sdk.SDKUid == "" && sdk.SDKToken == "" && sdk.SDKUserName == "" && Il2Cpp.SDKHandler.Current.LastLoginSDKUID == "", "logout clears all identity and calls game callback");
        }
        foreach (var helper in new Il2Cpp.BiliHelper[] { new Il2Cpp.BiliBiliSDK(), new Il2Cpp.BiliBiliSDKImpl() })
        {
            Reset(); AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear(); Il2Cpp.SDKHandler.Current.sdk = new Il2Cpp.QuickSDK();
            AutoLogin.Install(new HarmonyLib.Harmony(), () => new LocalLoginClient("unused", "unused").LoginAsync(), Resolve, "bilibili");
            helper.LoginSDK("synthetic-callback"); WaitCalls(1); helper.UploadRoleInfo(new()); helper.OpenUserCenter(); helper.LogoutSDK();
            Check(helper.NativeCalls == 0 && Il2Cpp.SDKHandler.Current.sdk.LogoutCalls == 1, helper.GetType().Name + " parameterized login/role/usercenter/logout hooks use active MainSDK");
        }
        Reset(); Il2Cpp.SDKHandler.Current.sdk = new Il2Cpp.UnknownSDK();
        var unknownUi = new Il2CppInutan.UILoginSystem { RegionInfo = new() }; unknownUi.OnReady(); AutoLogin.Tick();
        Check(LocalLoginClient.Calls == 0 && unknownUi.DoneCalls == 0 && unknownUi.GatewayCalls == 0, "unknown SDK fails closed before authentication");
        Reset(); AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear();
        try { AutoLogin.Install(new HarmonyLib.Harmony(), () => Task.FromResult(new LocalLoginResult("x", "x", "x")), Resolve, "unknown"); Check(false, "unknown channel rejected"); }
        catch (InvalidOperationException) { Check(HarmonyLib.Harmony.Hooks.Count == 0, "unknown channel rejected before hooks/authentication"); }
        AutoLogin.Install(new HarmonyLib.Harmony(), () => new LocalLoginClient("unused", "unused").LoginAsync(), Resolve, "steam");
        unknownUi = new() { RegionInfo = new() }; unknownUi.OnReady(); AutoLogin.Tick();
        Check(LocalLoginClient.Calls == 0 && unknownUi.DoneCalls == 0 && AutoLogin.DetectedChannel == null, "Steam channel with TapTap SDK fails closed");
        AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear();
        try
        {
            AutoLogin.Install(new HarmonyLib.Harmony(), () => Task.FromResult(new LocalLoginResult("x", "x", "x")), n => n == "Il2Cpp.QuickSDK" ? typeof(Il2Cpp.BadSDK) : Resolve(n));
            Check(false, "malformed optional hook rejected");
        }
        catch (InvalidOperationException) { Check(HarmonyLib.Harmony.Hooks.Count == 0, "malformed discovered hook fails before any patch"); }
        Reset(); var pendingUi = new Il2CppInutan.UILoginSystem { RegionInfo = new() }; pendingUi.OnReady(); WaitCalls(1);
        ((Il2Cpp.QuickSDK_cn_win)Il2Cpp.SDKHandler.Current.sdk).LogoutSDK();
        LocalLoginClient.Complete(new("stale", "stale", "stale")); AutoLogin.Tick();
        Check(pendingUi.DoneCalls == 0 && pendingUi.GatewayCalls == 0 && Il2Cpp.SDKHandler.Current.sdk.SDKUid == "", "logout discards pending authentication result");
        AutoLogin.Stop();
    }
    static void Behavior()
    {
        Reset();
        Check(HarmonyLib.Harmony.Hooks.Count >= 9, "common and discovered channel Harmony targets registered");
        Check(HarmonyLib.Harmony.Hooks.Values.Count(p => p.Postfix) == 1, "only OnReady uses postfix");
        var ui = new Il2CppInutan.UILoginSystem();
        ui.OnReady(); WaitCalls(1);
        for (int i = 0; i < 20; i++) { ui.OnStartGame("clicked"); Il2Cpp.SDKHandler.Current.LoginSDK(); AutoLogin.Tick(); }
        Check(LocalLoginClient.Calls == 1 && ui.GatewayCalls == 0, "repeated Start/Login clicks keep one pending authentication and no gateway");
        LocalLoginClient.Complete(new("uid-test", "name-test", "gateway-test")); WaitPending();
        Check(ui.DoneCalls == 0 && Il2Cpp.SDKHandler.Current._mainSDK.SDKUid == "", "task completion alone cannot mutate game state");
        AutoLogin.Tick();
        Check(ui.DoneCalls == 1 && ui.GatewayCalls == 0, "main-thread Tick applies login but waits for non-null RegionInfo");
        var sdk = (Il2Cpp.QuickSDK_cn_win)Il2Cpp.SDKHandler.Current._mainSDK;
        Check(sdk.SDKUid == "uid-test" && sdk.SDKToken == "gateway-test" && sdk.SDKUserName == "name-test", "login result copied into all SDK identity properties");
        ui.RegionInfo = new(); AutoLogin.Tick(); AutoLogin.Tick();
        Check(ui.GatewayCalls == 1 && ui.LastAddress == "uid-test", "region availability enters gateway exactly once with authenticated account");
        ui.OnStartGame("retry"); AutoLogin.Tick();
        Check(ui.GatewayCalls == 2 && LocalLoginClient.Calls == 1, "explicit gateway retry reuses successful authentication");
        Check(GameThread.Accesses.All(t => t == MainThread), "all game reflection property/callback access stays on main thread");
        Check(LocalLoginClient.Threads.All(t => t != MainThread), "authentication runs off main thread");
        sdk.UploadRoleInfo(new()); sdk.OpenUserCenter(); sdk.LogoutSDK();
        Check(sdk.NativeCalls == 0 && sdk.LogoutCalls == 1 && sdk.SDKUid == "" && sdk.SDKToken == "" && sdk.SDKUserName == "", "native SDK callbacks suppressed and logout clears identity");
        var iterator = new Il2Cpp.QuickSDK_cn_win._Init_d__2 { __4__this = sdk };
        Check(!iterator.MoveNext() && sdk.IsInit && iterator.NativeCalls == 0, "Init iterator marks IsInit and skips original SDK MoveNext");
        Reset(); ui = new() { RegionInfo = new() }; ui.OnReady(); WaitCalls(1);
        LocalLoginClient.Fail(new InvalidOperationException("secret request body")); WaitPending(); AutoLogin.Tick();
        Check(ui.GatewayCalls == 0 && ui.DoneCalls == 0, "authentication failure never enters gateway or emits login success");
        Check(MelonLoader.MelonLogger.Messages.Any(s => s.Contains("InvalidOperationException")) && !MelonLoader.MelonLogger.Messages.Any(s => s.Contains("secret request body")), "error logging includes type and excludes exception message");
        ui.OnStartGame("retry"); WaitCalls(2); LocalLoginClient.Complete(new("retry-uid", "retry-name", "retry-token")); WaitPending(); AutoLogin.Tick();
        Check(ui.GatewayCalls == 1 && ui.DoneCalls == 1, "Start retries failed authentication and enters after success");
        Reset(); ui = new() { RegionInfo = new() }; ui.OnReady(); WaitCalls(1); ui.Close();
        LocalLoginClient.Complete(new("closed", "closed", "closed")); WaitPending(); AutoLogin.Tick();
        Check(ui.GatewayCalls == 0 && ui.DoneCalls == 0, "Close while login pending prevents late completion entering gateway");
        Reset(); ui = new(); ui.OnReady(); WaitCalls(1); LocalLoginClient.Complete(new("closed", "closed", "closed")); WaitPending(); AutoLogin.Tick(); ui.Close(); ui.RegionInfo = new(); AutoLogin.Tick();
        Check(ui.GatewayCalls == 0, "Close after authentication but before region prevents entry");
        AutoLogin.Stop();
    }
}

internal static class GameThread
{
    internal static readonly List<int> Accesses = new();
    internal static void Record() => Accesses.Add(Environment.CurrentManagedThreadId);
}
