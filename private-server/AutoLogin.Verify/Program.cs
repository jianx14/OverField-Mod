using System.Reflection;
using Mono.Cecil;
using OverField.PrivateServer;

internal static class Program
{
    static int checks;
    internal static readonly int MainThread = Environment.CurrentManagedThreadId;
    const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;
    static void Check(bool ok, string label) { if (!ok) throw new Exception("FAIL " + label); checks++; Console.WriteLine("PASS " + label); }
    static Type? Resolve(string n) => typeof(Program).Assembly.GetType(n);
    static void Field(string n, object v) => typeof(AutoLogin).GetField(n, Private)!.SetValue(null, v);
    static void Due() => Field("_nextRetry", 0L);
    static void Wait() { if (!SpinWait.SpinUntil(() => ((Task?)typeof(AutoLogin).GetField("_pending", Private)!.GetValue(null))?.IsCompleted == true, 5000)) throw new TimeoutException(); }
    static Il2CppInutan.UILoginSystem Reset(string channel = "taptap", bool initialized = true)
    {
        AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear(); LocalLoginClient.Reset(); MelonLoader.MelonLogger.Messages.Clear(); GameThread.Accesses.Clear();
        Il2Cpp.SDKHandler.Current = new(); Il2Cpp.SDKHandler.Current.sdk.IsInit = initialized;
        Il2CppInutan.PlayerSystem.Current = new();
        AutoLogin.Install(new HarmonyLib.Harmony(), () => new LocalLoginClient("unused", "unused").LoginAsync(), Resolve, channel);
        return new() { RegionInfo = new() };
    }
    static void Complete(Il2CppInutan.UILoginSystem ui)
    {
        ui.OnReady();
        if (!SpinWait.SpinUntil(() => LocalLoginClient.Calls > 0, 5000)) throw new TimeoutException();
        LocalLoginClient.Complete(new("fixture-uid", "fixture-name", "fixture-ticket")); Wait(); AutoLogin.Tick();
    }
    static int Main()
    {
        try
        {
            using (var a = AssemblyDefinition.ReadAssembly(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../libs/Assembly-CSharp.dll"))))
            {
                var ui = a.MainModule.GetType("Il2CppInutan.UILoginSystem");
                foreach (var n in new[] { "OnReady", "OnSDKLoginDone", "OnStartGame", "Close" }) Check(ui.Methods.Any(m => m.Name == n), "actual TapTap UI contract " + n);
                var net = a.MainModule.GetType("Il2CppInutan.NetworkSystem");
                foreach (var n in new[] { "Login", "LoginYield", "ConnectAndLogin" }) Check(net.Methods.Any(m => m.Name == n), "actual TapTap network contract " + n);
                var paramType = a.MainModule.GetType("Il2Cpp.LoginParam");
                foreach (var n in new[] { "UID", "Token", "SuccessAction", "FailAction" }) Check(paramType.Properties.Single(p => p.Name == n).SetMethod != null, "actual writable LoginParam " + n);
                Check(net.Methods.Single(m => m.Name == "LoginYield").ReturnType.FullName == net.Methods.Single(m => m.Name == "ConnectAndLogin").ReturnType.FullName, "actual LoginYield and ConnectAndLogin coroutine return contract");
                var player = a.MainModule.GetType("Il2CppInutan.PlayerSystem");
                Check(player.Properties.Any(p => p.Name == "PlayerEntities" && p.GetMethod != null) && player.Methods.Any(m => m.Name == "OnInit" && m.Parameters.Count == 0), "actual PlayerSystem init and registry contract");
                var getter = a.MainModule.GetType("Il2Cpp.SDKHandler").Properties.Single(p => p.Name == "_mainSDK").GetMethod;
                Check(getter.Body.Instructions.Any(i => i.Operand is GenericInstanceMethod m && m.DeclaringType.FullName.EndsWith("Il2CppObjectPool") && m.GenericArguments.Single().FullName == "Il2Cpp.MainSDK"), "actual SDK getter requests declared MainSDK wrapper rather than concrete channel type");
                var sdk = a.MainModule.GetType("Il2Cpp.MainSDK");
                Check(sdk.Methods.Single(m => m.Name == "LoginSDK").Body.Instructions.Any(i => i.Operand is FieldReference f && f.Name.Contains("_Abstract_")), "actual MainSDK abstract native wrapper exists");
            }
            var screen = Reset();
            Check(!HarmonyLib.Harmony.Hooks.Keys.Any(n => n.Contains("QuickSDK") || n.Contains("MainSDK.") || n.Contains("BiliBiliSDK")), "no ICF platform stub / abstract SDK / coroutine detours");
            Complete(screen);
            Check(screen.DoneCalls == 1 && screen.GatewayCalls == 1, "initialized TapTap callback and gateway once");
            screen.OnReady(); AutoLogin.Tick(); Check(LocalLoginClient.Calls == 1 && screen.DoneCalls == 1 && screen.GatewayCalls == 1, "duplicate ready does not authenticate or enter again");
            screen.OnStartGame("retry"); AutoLogin.Tick(); Check(screen.GatewayCalls == 2 && LocalLoginClient.Calls == 1, "explicit gateway retry reuses authenticated session");
            Check(GameThread.Accesses.All(t => t == MainThread) && LocalLoginClient.Threads.All(t => t != MainThread), "game work main thread; authentication pool thread");
            Check(AutoLogin.ProgressMessage == null, "progress cleared after requested gateway entry");
            screen = Reset(); Il2Cpp.SDKHandler.Current.sdk = new Il2Cpp.MainSDK { IsInit = true }; Complete(screen);
            Check(screen.DoneCalls == 1 && screen.GatewayCalls == 1 && AutoLogin.DetectedChannel == "taptap", "validated TapTap build accepts declared MainSDK wrapper and authenticates");
            screen = Reset(); Il2Cpp.SDKHandler.Current.sdk = new Il2Cpp.MainSDK(); Complete(screen); Field("_readyAt", Environment.TickCount64 - 4000); AutoLogin.Tick();
            Check(screen.DoneCalls == 0 && screen.GatewayCalls == 1, "uninitialized declared wrapper retains timed direct fallback");
            foreach (var bad in new Il2Cpp.MainSDK[] { new Il2Cpp.UnknownSDK(), new Il2Cpp.QuickSDK_Oversea_steam() })
            {
                screen = Reset(); Il2Cpp.SDKHandler.Current.sdk = bad; screen.OnReady(); AutoLogin.Tick();
                Check(LocalLoginClient.Calls == 0 && screen.GatewayCalls == 0, "explicit TapTap still rejects " + bad.GetType().Name);
            }
            screen = Reset(initialized: false); Complete(screen);
            Check(screen.DoneCalls == 0 && screen.GatewayCalls == 0 && AutoLogin.ProgressMessage != null, "async QuickSDK init gets wall clock grace period");
            Il2Cpp.SDKHandler.Current.sdk.IsInit = true; AutoLogin.Tick(); Check(screen.DoneCalls == 1 && screen.GatewayCalls == 1, "late native initialization resumes without reauthentication");
            screen = Reset(initialized: false); Complete(screen); Field("_readyAt", Environment.TickCount64 - 4000); AutoLogin.Tick();
            Check(screen.DoneCalls == 0 && screen.GatewayCalls == 1 && screen.LastLoginAccount == "fixture-uid" && screen._currELoginType == 0, "QuickSDK timeout switches to account mode");
            screen = Reset("bilibili"); Il2Cpp.SDKHandler.Current.sdk = null!; Complete(screen);
            Check(screen.DoneCalls == 0 && screen.GatewayCalls == 1 && Il2Cpp.SDKHandler.Current.LastLoginSDKUID == "fixture-uid", "Bili direct mode works without MainSDK object");
            var network = new Il2CppInutan.NetworkSystem(); var param = new Il2Cpp.LoginParam();
            typeof(AutoLogin).GetMethod("NetworkLogin", Private)!.Invoke(null, new object[] { param });
            Check(param.UID == "fixture-uid" && param.Token == "fixture-ticket", "Network.Login binds current authenticated credentials");
            var success = new object(); var failure = new object(); object?[] args = { network, success, failure, null };
            var yield = typeof(AutoLogin).GetMethod("LoginYield", Private)!.MakeGenericMethod(typeof(Il2CppInutan.FakeCoroutine));
            Check(yield.Invoke(null, args) is false && args[3] is Il2CppInutan.FakeCoroutine && network.Last!.SuccessAction == success && network.Last.FailAction == failure && network.Host == "127.0.0.1", "Bili typed LoginYield returns direct coroutine with endpoint and callbacks");
            Check(network.Last!.AccountOSType == 7 && network.Last.DeviceUUID == "fixture-device", "optional platform OS and device metadata populated");
            Il2Cpp.SDKUtils.Throw = UnityEngine.SystemInfo.Throw = true;
            Check(yield.Invoke(null, args) is false && args[3] is Il2CppInutan.FakeCoroutine && network.Last!.DeviceUUID == "" && !MelonLoader.MelonLogger.Messages.Any(s => s.Contains("SECRET")), "optional platform helper errors do not stop login or leak raw messages");
            Il2Cpp.SDKUtils.Throw = UnityEngine.SystemInfo.Throw = false;
            screen.RegionInfo = null; args[3] = new Il2CppInutan.FakeCoroutine();
            Check(yield.Invoke(null, args) is false && args[3] == null && !MelonLoader.MelonLogger.Messages.Any(s => s.Contains("fixture-ticket")), "direct coroutine failure contains exception and never falls through to publisher");
            screen = Reset(); var delayedHandler = Il2Cpp.SDKHandler.Current; Il2Cpp.SDKHandler.Current = null!; screen.OnReady();
            Check(LocalLoginClient.Calls == 0, "missing asynchronous SDK handler delays authentication");
            Il2Cpp.SDKHandler.Current = delayedHandler; Due(); AutoLogin.Tick();
            Check(SpinWait.SpinUntil(() => LocalLoginClient.Calls == 1, 5000), "SDK handler availability resumes automatically");
            LocalLoginClient.Complete(new("fixture-uid", "fixture-name", "fixture-ticket")); Wait(); AutoLogin.Tick();
            screen = Reset(); screen.ThrowDone = 1; Complete(screen); Check(screen.GatewayCalls == 0, "callback failure prevents gateway");
            Due(); AutoLogin.Tick(); Check(screen.DoneCalls == 1 && screen.GatewayCalls == 1 && LocalLoginClient.Calls == 1, "callback failure recovers without repeating auth");
            screen = Reset(); Il2CppInutan.PlayerSystem.Current.FailInit = 2; Complete(screen); Check(screen.GatewayCalls == 0, "player initialization delays gateway");
            Due(); AutoLogin.Tick(); Due(); AutoLogin.Tick(); Check(screen.GatewayCalls == 1 && Il2CppInutan.PlayerSystem.Current.InitCalls == 3, "player init retries until registered before gateway");
            screen = Reset(); screen.ThrowStart = 20; Complete(screen); for (int i = 0; i < 20; i++) { Due(); AutoLogin.Tick(); }
            Check(screen.StartAttempts == 5 && screen.GatewayCalls == 0, "gateway retry bounded at five failures");
            screen.ThrowStart = 0; screen.OnStartGame("retry"); AutoLogin.Tick(); Check(screen.GatewayCalls == 1, "manual Start resets exhausted recovery");
            screen = Reset(); screen.OnReady();
            if (!SpinWait.SpinUntil(() => LocalLoginClient.Calls == 1, 5000)) throw new TimeoutException();
            screen.Close(); LocalLoginClient.Complete(new("stale", "stale", "stale")); AutoLogin.Tick(); Check(screen.GatewayCalls == 0 && AutoLogin.ProgressMessage == null, "closed screen drops pending authentication result");
            screen = Reset(); Complete(screen); screen.Close(); var reopened = new Il2CppInutan.UILoginSystem { RegionInfo = new() }; reopened.OnReady();
            Check(SpinWait.SpinUntil(() => LocalLoginClient.Calls == 2, 5000) && reopened.GatewayCalls == 0, "later login screen waits for its own authentication");
            LocalLoginClient.Complete(new("fresh", "fresh", "fresh")); Wait(); AutoLogin.Tick();
            screen = Reset(); screen.OnReady(); if (!SpinWait.SpinUntil(() => LocalLoginClient.Calls == 1, 5000)) throw new TimeoutException();
            LocalLoginClient.Fail(new InvalidOperationException("SECRET request")); Wait(); AutoLogin.Tick();
            Check(screen.GatewayCalls == 0 && !MelonLoader.MelonLogger.Messages.Any(s => s.Contains("SECRET")), "authentication error never enters gateway or logs raw error");
            screen.OnStartGame("retry"); Check(SpinWait.SpinUntil(() => LocalLoginClient.Calls == 2, 5000), "failed authentication can retry explicitly");
            AutoLogin.Stop(); HarmonyLib.Harmony.Hooks.Clear(); NativeHookGuard.Available = m => m.Name != "OnStartGame";
            try { AutoLogin.Install(new HarmonyLib.Harmony(), () => Task.FromResult(new LocalLoginResult("x", "x", "x")), Resolve, "taptap"); throw new Exception("guard missing"); }
            catch (InvalidOperationException) { Check(HarmonyLib.Harmony.Hooks.Count == 0, "null mandatory native entry rejected before first hook"); }
            finally { NativeHookGuard.Available = _ => true; }
            foreach (var channel in new[] { "steam", "unknown" })
            {
                try { AutoLogin.Install(new HarmonyLib.Harmony(), () => Task.FromResult(new LocalLoginResult("x", "x", "x")), Resolve, channel); throw new Exception("bad channel accepted"); }
                catch (InvalidOperationException) { Check(HarmonyLib.Harmony.Hooks.Count == 0, channel + " rejected before hooks"); }
            }
            AutoLogin.Stop(); Console.WriteLine("RESULT " + checks + " passed"); return 0;
        }
        catch (Exception e) { Console.Error.WriteLine(e); return 1; }
    }
}
internal static class GameThread
{
    internal static readonly List<int> Accesses = new();
    internal static void Record() => Accesses.Add(Environment.CurrentManagedThreadId);
}
