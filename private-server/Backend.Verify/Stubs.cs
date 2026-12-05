using System.Reflection;

namespace BackendVerification
{
    public static class Probe
    {
        public static int Patches, Unpatches, GuideInstalls, TunnelConstructors, TunnelStarts, TunnelDisposes;
        public static int LoginInstalls, LoginStops, LoginTicks, SdkScans, TargetValidations, OtherInstalls, FashionInstalls;
        public static readonly List<string> Messages = new();
        public static readonly List<string> Errors = new();
        public static Assembly[] GetAssemblies(AppDomain domain) { SdkScans++; return domain.GetAssemblies(); }
        public static void Reset()
        {
            Patches = Unpatches = GuideInstalls = TunnelConstructors = TunnelStarts = TunnelDisposes = 0;
            LoginInstalls = LoginStops = LoginTicks = SdkScans = TargetValidations = OtherInstalls = FashionInstalls = 0;
            Messages.Clear(); Errors.Clear();
        }
    }
}

namespace HarmonyLib
{
    public sealed class Harmony
    {
        public Harmony(string id) { }
        public void Patch(MethodInfo original, HarmonyMethod? prefix = null, HarmonyMethod? postfix = null) => BackendVerification.Probe.Patches++;
        public void UnpatchSelf() => BackendVerification.Probe.Unpatches++;
    }
    public sealed class HarmonyMethod { public HarmonyMethod(MethodInfo method) { } }
}

namespace MelonLoader
{
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class MelonInfoAttribute : Attribute
    { public MelonInfoAttribute(Type type, string name, string version, string author) { } }
    [AttributeUsage(AttributeTargets.Assembly)]
    public sealed class MelonPlatformDomainAttribute : Attribute
    {
        public MelonPlatformDomainAttribute(CompatibleDomains domain) { }
        public enum CompatibleDomains { IL2CPP }
    }
    public abstract class MelonMod
    {
        public HarmonyLib.Harmony HarmonyInstance { get; } = new("Backend.Verify");
        public virtual void OnInitializeMelon() { }
        public virtual void OnUpdate() { }
        public virtual void OnGUI() { }
        public virtual void OnDeinitializeMelon() { }
    }
    public static class MelonLogger
    {
        public static void Msg(string text) => BackendVerification.Probe.Messages.Add(text);
        public static void Warning(string text) => BackendVerification.Probe.Messages.Add(text);
        public static void Error(string text) => BackendVerification.Probe.Errors.Add(text);
    }
}

namespace OverField.PrivateServer
{
    public sealed class TunnelClient : IDisposable
    {
        public TunnelClient(string remote, string key, Action<string> log) => BackendVerification.Probe.TunnelConstructors++;
        public void Start() => BackendVerification.Probe.TunnelStarts++;
        public void Dispose() => BackendVerification.Probe.TunnelDisposes++;
    }
    public static class RedirectPolicy
    {
        public static Uri ValidateTarget(string target) { BackendVerification.Probe.TargetValidations++; return new Uri(target); }
        public static bool TryRewrite(string original, Uri target, out string rewritten) { rewritten = original; return false; }
    }
    internal static class DefaultRegionSelection { internal static bool Install(HarmonyLib.Harmony harmony) => true; internal static void Stop() { } }
    internal static class SceneFashionCompatibility { internal static void Install(HarmonyLib.Harmony harmony) => BackendVerification.Probe.FashionInstalls++; }
    internal static class OFSFCameraGuard { internal static void Install(HarmonyLib.Harmony harmony, string gameRoot) { } internal static void Tick() { } internal static void Stop() { } }
    internal static class OFSFLoginProgressUI { internal static void Draw(string? message) { } }
    public static class AutoLogin
    {
        internal static string? ProgressMessage => null;
        public static void Install(HarmonyLib.Harmony harmony, string url, string accountPath) => BackendVerification.Probe.LoginInstalls++;
        public static void Install(HarmonyLib.Harmony harmony, Func<Task<LocalLoginResult>> authenticate, string? channel = null) => BackendVerification.Probe.LoginInstalls++;
        public static void Stop() => BackendVerification.Probe.LoginStops++;
        public static void Tick() => BackendVerification.Probe.LoginTicks++;
    }
    public sealed class OFSFRegistrationUI : IDisposable
    {
        public OFSFRegistrationUI(string endpoint, Func<string,bool,Task<(string Id,byte[] Image)>> challenge, Func<string,string,string,string,Task> register, Func<string,string,string,string,Task> login) { }
        public bool Completed => false;
        public bool Cancelled => false;
        public bool RegistrationConfirmed => false;
        public void Tick() { }
        public void OnGUI() { }
        public void Dispose() { }
    }
    public sealed record OFSFRegistrationChallenge(string CaptchaId, byte[] ImagePng);
    public sealed class LocalLoginResult { }
    public sealed class OFSFClient : IDisposable
    {
        public OFSFClient(string endpoint, string path, Action<string>? diagnostic = null, IReadOnlyList<string>? candidates = null) { }
        public Task<LocalLoginResult> LoginAsync() => Task.FromResult(new LocalLoginResult());
        public Task<OFSFRegistrationChallenge> GetAccountChallengeAsync(string username, bool registering) => Task.FromResult(new OFSFRegistrationChallenge("fixture", Array.Empty<byte>()));
        public Task RegisterAndSaveAsync(string username, string password, string id, string answer) => Task.CompletedTask;
        public Task<LocalLoginResult> LoginAndSaveAsync(string username, string password, string id, string answer) => LoginAsync();
        public Task<byte[]?> GetPhotoAsync(string path, CancellationToken ct) => Task.FromResult<byte[]?>(null);
        public int StartGameBridge() => 11001;
        public void Dispose() { }
    }
    public sealed class OFSFDispatch : IDisposable
    {
        public OFSFDispatch(string root, int port, Func<string,CancellationToken,Task<byte[]?>>? fetch = null) { _ = Path.GetFullPath(root); }
        public string BaseUrl => "http://127.0.0.1:18082";
        public string ChannelName => "taptap";
        public string ProgramBuild => "2026-10-21-14-05-50";
        public string CurrentVersion => ProgramBuild + "_2026-11-25-19-54-41";
        public bool RestoredCharacterResources => false;
        public void Start() { }
        public void Dispose() { }
    }
    internal static class NativeHookGuard
    {
        internal static bool CanPatch(MethodInfo method) => true;
        internal static void RequirePatchable(MethodInfo method) { }
    }
    public static class OFSFResourceConfirm { public static void Install(HarmonyLib.Harmony harmony) { } }
    public static class OFSFSteamConfig { public static void Install(string origin, string build) { } }
    public static class DisableGuides { public static void Install(HarmonyLib.Harmony harmony) => BackendVerification.Probe.GuideInstalls++; }
    public static class SkipHotUpdate { public static void Install(HarmonyLib.Harmony harmony) => BackendVerification.Probe.OtherInstalls++; }
    public static class SandboxGacha { public static void Install(HarmonyLib.Harmony harmony) => BackendVerification.Probe.OtherInstalls++; }
    public static class ErrorOverlay { public static void Install(HarmonyLib.Harmony harmony) => BackendVerification.Probe.OtherInstalls++; }
}

// Discoverable fake game entry points prove the reflection probe is live in Lolo mode.
namespace Il2Cpp { public static class HttpUtils { public static void Post(string url) { } } }
namespace Il2CppInutan
{
    public sealed class NetworkSystem
    {
        public void SetConnectInfo(string host, ushort port) { }
        public void Connect(string host, ushort port) { }
        public void SetLogConnectInfo(string host, ushort port) { }
        public void ConnectLog(string host, ushort port) { }
    }
}
