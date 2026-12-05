using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using BackendVerification;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OverField.PrivateServer;

// Instrument only the test assembly in memory. Production files are never rewritten.
using var compiled = AssemblyDefinition.ReadAssembly(Assembly.GetExecutingAssembly().Location);
var initializer = compiled.MainModule.Types.Single(t => t.FullName == "OverField.PrivateServer.PrivateServerMod")
    .Methods.Single(m => m.Name == "OnInitializeMelon");
// Regression: startup/lifecycle must never load the retired lazy-singleton snapshot observer.
var lifecycle = initializer.DeclaringType.Methods.Where(m => m.HasBody).ToArray();
if (compiled.MainModule.Types.Any(t => t.FullName == "OverField.PrivateServer.SceneDiagnostics") ||
    lifecycle.SelectMany(m => m.Body.Instructions).Any(i => i.Operand is MethodReference r && r.DeclaringType.FullName == "OverField.PrivateServer.SceneDiagnostics"))
    throw new Exception("Startup singleton snapshots must remain absent: they can initialize native systems before gameplay.");
using (var product = AssemblyDefinition.ReadAssembly(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../private-server/client/OverField.PrivateServer.dll"))))
{
    if (product.MainModule.Types.Any(t => t.FullName == "OverField.PrivateServer.SceneDiagnostics") ||
        product.MainModule.GetTypeReferences().Any(t => t.FullName == "OverField.PrivateServer.SceneDiagnostics"))
        throw new Exception("Production DLL still contains the retired singleton snapshot observer.");
}
Console.WriteLine("PASS production DLL and lifecycle never load or call startup singleton snapshot observer");
var scanProxy = compiled.MainModule.Types.Single(t => t.FullName == "BackendVerification.Probe")
    .Methods.Single(m => m.Name == "GetAssemblies");
int instrumented = 0;
foreach (var instruction in initializer.Body.Instructions)
{
    if (instruction.Operand is MethodReference method && method.DeclaringType.FullName == "System.AppDomain" && method.Name == "GetAssemblies")
    {
        instruction.OpCode = OpCodes.Call;
        instruction.Operand = scanProxy;
        instrumented++;
    }
}
if (instrumented != 2) throw new Exception($"Expected both production SDK assembly scan sites; found {instrumented}. Review instrumentation after production changes.");
using var image = new MemoryStream();
compiled.Write(image);
image.Position = 0;
var context = new AssemblyLoadContext("Backend.Verify.Instrumented", isCollectible: true);
try
{
    var assembly = context.LoadFromStream(image);
    assembly.GetType("BackendVerification.Cases")!.GetMethod("Run")!.Invoke(null, null);
}
catch (TargetInvocationException e) when (e.InnerException != null)
{
    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.InnerException).Throw();
}
finally { context.Unload(); }

namespace BackendVerification
{
    public static class Cases
    {
        private static int _passed;
        public static void Run()
        {
            var path = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "UserData", "private-server.json");
            byte[]? existing = File.Exists(path) ? File.ReadAllBytes(path) : null;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var environment = new[] { "OF_LOCAL_GAME_PORT", "OF_SF_REALM_URL" }.ToDictionary(k => k, Environment.GetEnvironmentVariable);
            foreach (var key in environment.Keys) Environment.SetEnvironmentVariable(key, null);
            try
            {
                AccountSetupContract().GetAwaiter().GetResult();
                PolicyContract();
                LauncherDetectionContract(path);
                foreach (var backend in new[] { "OFSFLauncher", "ofsflauncher", "oFsFlAuNcHeR" })
                {
                    var mod = Initialize(path, JsonSerializer.Serialize(new
                    {
                        LoginBackend = backend, Enabled = true, TunnelEnabled = true, DisableGuides = true,
                        AutoLogin = true, SkipHotUpdate = true, SandboxGacha = true, HideErrorOverlay = true,
                        BaseUrl = "this would fail target validation", GatewayPort = 0, LogPort = 0
                    }));
                    mod.OnUpdate();
                    mod.OnDeinitializeMelon();
                    NoWork();
                    Require(Probe.LoginTicks == 0 && Probe.LoginStops == 0 && Probe.TunnelDisposes == 0, "external launcher lifecycle must leave login/tunnel untouched");
                    Require(Probe.Errors.Count == 0, "external launcher should return successfully");
                    Require(Probe.Messages.Any(m => m.Contains("OF_SF launcher owns login/dispatch/game gateway", StringComparison.OrdinalIgnoreCase)), "external ownership log missing");
                    Pass($"{backend}: patch=0 tunnel=0 login=0 SDK-reflection=0 guides=0; ownership log present");
                }
                foreach (var backend in new string?[] { "UnknownBackend", "", null })
                {
                    Initialize(path, JsonSerializer.Serialize(new { LoginBackend = backend, Enabled = true, TunnelEnabled = true, DisableGuides = true }));
                    NoWork();
                    Require(Probe.Errors.Any(m => m.Contains("disabled", StringComparison.OrdinalIgnoreCase)), "unknown mode must disable initialization");
                    Require(Probe.Unpatches == 1 && Probe.LoginStops == 1, "unknown mode should execute normal failure cleanup");
                    Pass($"unknown backend {JsonSerializer.Serialize(backend)}: disabled; patch=0 tunnel=0 login=0 SDK-reflection=0 guides=0");
                }
                foreach (var backend in new[] { (string?)null, "Lolo", "lOlO" })
                {
                    var config = backend == null ? "{\"Enabled\":false,\"DisableGuides\":false}" : JsonSerializer.Serialize(new { LoginBackend = backend, Enabled = false, DisableGuides = false });
                    Initialize(path, config);
                    NoWork();
                    Require(Probe.Errors.Count == 0, "legacy disabled config must remain valid");
                    Require(Probe.Messages.Any(m => m.Contains("Disabled in config", StringComparison.OrdinalIgnoreCase)), "legacy disabled log missing");
                    Pass($"{backend ?? "missing LoginBackend"}: legacy disabled behavior retained");
                }
                // Preserve the pre-existing behavior that DisableGuides works independently of Enabled.
                Initialize(path, "{\"Enabled\":false,\"DisableGuides\":true}");
                Require(Probe.GuideInstalls == 1 && Probe.Patches == 0 && Probe.SdkScans == 0 && Probe.Errors.Count == 0, "legacy independent guide behavior changed");
                Pass("legacy missing backend: disabled redirect still installs requested guide suppression");

                Initialize(path, "{\"LoginBackend\":\"Lolo\",\"Enabled\":true,\"DisableGuides\":false,\"AutoLogin\":true,\"SandboxGacha\":false,\"HideErrorOverlay\":false}");
                Require(Probe.SdkScans == 9 && Probe.Patches >= 5 && Probe.LoginInstalls == 1 && Probe.TargetValidations == 1 && Probe.Errors.Count == 0,
                    $"positive control mismatch: scans={Probe.SdkScans}, patches={Probe.Patches}, login={Probe.LoginInstalls}, validations={Probe.TargetValidations}; errors={string.Join(" | ", Probe.Errors)}");
                Pass($"Lolo enabled positive control: SDK-reflection={Probe.SdkScans}, patches={Probe.Patches}, login={Probe.LoginInstalls}");

                foreach (var mode in new[] { "OFSFDirect", "ofsfDIRECT" })
                {
                    var directMod = Initialize(path, JsonSerializer.Serialize(new { LoginBackend = mode, Enabled = true, DisableGuides = true, TunnelEnabled = true, AutoLogin = false, SandboxGacha = true, HideErrorOverlay = true, SkipHotUpdate = true }));
                    Require(Probe.Errors.Count == 0 && Probe.LoginInstalls == 1 && Probe.TunnelConstructors == 0 && Probe.GuideInstalls == 0 && Probe.OtherInstalls == 0 && Probe.FashionInstalls == 1,
                        "direct mode must own authentication and suppress Lolo-only extensions");
                    directMod.OnDeinitializeMelon();
                    Pass(mode + ": direct login installed; no old tunnel/guides/gacha/overlay");
                }
                var baseDirectory = AppDomain.CurrentDomain.GetData("APP_CONTEXT_BASE_DIRECTORY");
                var workingDirectory = Environment.CurrentDirectory;
                try
                {
                    Environment.CurrentDirectory = Path.GetDirectoryName(Path.GetDirectoryName(path))!;
                    AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", "");
                    Require(AppDomain.CurrentDomain.BaseDirectory == "", "failed to emulate native host with empty base directory");
                    try { _ = new OFSFDispatch(AppDomain.CurrentDomain.BaseDirectory, 11001); throw new Exception("old path unexpectedly valid"); }
                    catch (ArgumentException) { }
                    var directMod = Initialize(path, "{\"LoginBackend\":\"OFSFDirect\",\"Enabled\":true}");
                    Require(Probe.Errors.Count == 0 && Probe.LoginInstalls == 1, "empty host base directory must resolve working directory: " + string.Join(" | ", Probe.Errors));
                    directMod.OnDeinitializeMelon();
                    Pass("empty native-host BaseDirectory: old dispatch argument reproduces error; fixed entrypoint loads config and installs direct login");
                }
                finally
                {
                    AppDomain.CurrentDomain.SetData("APP_CONTEXT_BASE_DIRECTORY", baseDirectory);
                    Environment.CurrentDirectory = workingDirectory;
                }
                Initialize(path, "{\"LoginBackend\":\"OFSFDirect\",\"Enabled\":false,\"DisableGuides\":true}");
                NoWork();
                Pass("disabled direct mode installs nothing");
                File.Delete(path);
                Probe.Reset();
                new PrivateServerMod().OnInitializeMelon();
                using var generated = JsonDocument.Parse(File.ReadAllText(path));
                Require(generated.RootElement.GetProperty("LoginBackend").GetString() == "Lolo", "new config must default LoginBackend to Lolo");
                NoWork();
                Pass("generated config defaults LoginBackend to Lolo");
                Console.WriteLine($"PASS: {_passed} backend verification cases; linked production entrypoint/policy; both SDK reflection sites measured; no game/native assemblies loaded.");
            }
            finally
            {
                foreach (var pair in environment) Environment.SetEnvironmentVariable(pair.Key, pair.Value);
                if (existing != null) File.WriteAllBytes(path, existing);
                else if (File.Exists(path)) File.Delete(path);
            }
        }
        private static async Task AccountSetupContract()
        {
            var account = Path.Combine(AppContext.BaseDirectory, "account-setup-" + Guid.NewGuid().ToString("N") + ".json");
            int calls = 0;
            try
            {
                using var setup = new OFSFAccountSetup(account, () => { calls++; return Task.FromResult(new LocalLoginResult()); });
                var waiting = setup.LoginAsync();
                Require(setup.IsRequested && !waiting.IsCompleted && calls == 0, "missing account must wait without authenticating");
                Require(!setup.Complete(), "missing account cannot complete setup");
                setup.Cancel();
                try { await waiting; throw new Exception("cancelled setup accepted"); } catch (OperationCanceledException) { }
                var retry = setup.LoginAsync();
                Require(setup.IsRequested && !retry.IsCompleted, "cancelled setup must reopen on explicit retry");
                File.WriteAllText(account, "fixture");
                Require(setup.Complete(), "saved account should release pending login");
                await retry;
                await setup.LoginAsync();
                Require(calls == 2 && !setup.IsRequested, "saved account should automatically authenticate without prompting");
                File.Delete(account);
                var first = setup.LoginAsync();
                var prepared = new LocalLoginResult();
                setup.UseFirstLogin(prepared);
                File.WriteAllText(account, "fixture");
                setup.Complete();
                Require(ReferenceEquals(await first, prepared) && calls == 2, "first login must reuse validated grant without another password login");
                await setup.LoginAsync();
                Require(calls == 3, "first login grant should be consumed only once");
                File.Delete(account);
                var stopped = setup.LoginAsync();
                setup.Dispose();
                try { await stopped; throw new Exception("disposed pending login accepted"); } catch (OperationCanceledException) { }
                Pass("first-use setup waits/cancels/reopens; saved account auto-logins; disposal releases waiters");
            }
            finally { if (File.Exists(account)) File.Delete(account); }
        }
        private static void LauncherDetectionContract(string path)
        {
            bool Detect(string? port, string? realm) => LoginBackendPolicy.HasLauncherStartupMarkers(
                key => key switch { "OF_LOCAL_GAME_PORT" => port, "OF_SF_REALM_URL" => realm, _ => throw new Exception("must not read tickets or other environment") });
            Require(Detect("11033", "https://realm.example:18443") && Detect("65535", "https://[::1]:18443/"), "valid launcher startup markers rejected");
            Pass("launcher markers: HTTPS origin plus bounded game port; no ticket access");
            foreach (string? port in new[] { null, "", "0", "65536", "-1", " 11033", "+11033", "1e3", "１２３", "0011033" })
                Require(!Detect(port, "https://realm.example:18443"), "invalid launcher port detected");
            foreach (string? realm in new[] { null, "", "http://realm.example", "https://user:secret@realm.example", "https://realm.example/path", "https://realm.example/?token=secret", "https://realm.example/#fragment", " https://realm.example", "not a URL" })
                Require(!Detect("11033", realm), "invalid launcher origin detected");
            Pass("missing, malformed, incomplete launcher markers rejected");
            try
            {
                Environment.SetEnvironmentVariable("OF_LOCAL_GAME_PORT", "11033");
                Environment.SetEnvironmentVariable("OF_SF_REALM_URL", "https://realm.example:18443");
                foreach (string backend in new[] { "OFSFDirect", "Lolo" })
                {
                    string config = JsonSerializer.Serialize(new { LoginBackend = backend, Enabled = true, DisableGuides = true, TunnelEnabled = true, AutoLogin = true, BaseUrl = "invalid", GatewayPort = 0 });
                    var mod = Initialize(path, config);
                    mod.OnUpdate(); mod.OnGUI(); mod.OnDeinitializeMelon();
                    NoWork();
                    Require(Probe.Errors.Count == 0 && Probe.LoginTicks == 0 && Probe.LoginStops == 0 && Probe.TunnelDisposes == 0, "automatic launcher ownership must leave lifecycle untouched");
                    Require(Probe.Messages.Any(m => m.Contains("startup markers detected")) && !Probe.Messages.Any(m => m.Contains("realm.example")), "detection log missing or exposes realm");
                    Require(File.ReadAllText(path) == config, "automatic detection must not rewrite saved backend");
                    Pass(backend + ": automatic launcher detection before patches, no config rewrite, safe lifecycle");
                }
            }
            finally
            {
                Environment.SetEnvironmentVariable("OF_LOCAL_GAME_PORT", null);
                Environment.SetEnvironmentVariable("OF_SF_REALM_URL", null);
            }
            var direct = Initialize(path, "{\"LoginBackend\":\"OFSFDirect\",\"Enabled\":true}");
            Require(Probe.LoginInstalls == 1 && Probe.Errors.Count == 0, "ordinary next launch must use original direct backend");
            direct.OnUpdate();
            Require(Probe.LoginTicks == 1, "ordinary launch must not retain launcher lifecycle state");
            direct.OnDeinitializeMelon();
            Pass("next process without launcher markers resumes configured direct login");
        }

        private static void PolicyContract()
        {
            foreach (var value in new[] { "Lolo", "lolo", "LOLO", "lOlO" }) Require(!LoginBackendPolicy.UseExternalLauncher(value), "Lolo policy mismatch");
            foreach (var value in new[] { "OFSFLauncher", "ofsflauncher", "OFSFLAUNCHER", "oFsFlAuNcHeR" }) Require(LoginBackendPolicy.UseExternalLauncher(value), "launcher policy mismatch");
            foreach (var value in new[] { "unknown", "", "Lolo!", "OFSF" })
            {
                try { LoginBackendPolicy.UseExternalLauncher(value); throw new Exception("unknown backend accepted: " + value); }
                catch (ArgumentException) { }
            }
            Pass("public policy: accepted modes are case insensitive; unknown modes throw ArgumentException");
        }
        private static PrivateServerMod Initialize(string path, string json)
        {
            File.WriteAllText(path, json);
            Probe.Reset();
            var mod = new PrivateServerMod();
            mod.OnInitializeMelon();
            return mod;
        }
        private static void NoWork()
        {
            Require(Probe.Patches == 0 && Probe.GuideInstalls == 0 && Probe.OtherInstalls == 0, "unexpected patch/plugin installation");
            Require(Probe.TunnelConstructors == 0 && Probe.TunnelStarts == 0, "unexpected tunnel creation/start");
            Require(Probe.LoginInstalls == 0 && Probe.FashionInstalls == 0, "unexpected login/fashion installation");
            Require(Probe.SdkScans == 0, "unexpected SDK assembly reflection");
            Require(Probe.TargetValidations == 0, "unexpected redirect target validation");
        }
        private static void Require(bool condition, string message) { if (!condition) throw new Exception(message); }
        private static void Pass(string message) { _passed++; Console.WriteLine("PASS " + message); }
    }
}
