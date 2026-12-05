using System.Reflection;
using System.Text.Json;
using HarmonyLib;
using MelonLoader;

[assembly: MelonInfo(typeof(OverField.PrivateServer.PrivateServerMod), "OverField Local Server Redirect", "0.9.13", "Local")]
[assembly: MelonPlatformDomain(MelonPlatformDomainAttribute.CompatibleDomains.IL2CPP)]

namespace OverField.PrivateServer;

public sealed class PrivateServerMod : MelonMod
{
    private static Uri? _target;
    private static string? _gatewayHost;
    private static ushort _gatewayPort;
    private static ushort _logPort;
    private TunnelClient? _tunnel;
    private bool _externalLauncher;
    private OFSFClient? _ofsf;
    private OFSFDispatch? _dispatch;
    private OFSFAccountSetup? _accountSetup;
    private OFSFRegistrationUI? _registrationUi;
    private string _ofsfEndpoint = "";
    private bool _accountSaveRecovery;
    private sealed class Settings
    {
        public bool Enabled { get; set; }
        public string LoginBackend { get; set; } = "Lolo";
        public string OFSFEndpoint { get; set; } = OFSFNodeSelector.DefaultLinks[0];
        public bool OFSFAutoSelect { get; set; } = true;
        public string[] OFSFEndpoints { get; set; } = OFSFNodeSelector.DefaultLinks.ToArray();
        public string BaseUrl { get; set; } = "http://127.0.0.1:18080";
        public string GatewayHost { get; set; } = "127.0.0.1";
        public ushort GatewayPort { get; set; } = 11000;
        public ushort LogPort { get; set; } = 12000;
        public bool TunnelEnabled { get; set; }
        public string TunnelRemote { get; set; } = "relay.example.com:50505";
        public string TunnelKey { get; set; } = "";
        public bool SkipHotUpdate { get; set; }
        public bool HideErrorOverlay { get; set; } = true;
        public bool SandboxGacha { get; set; } = true;
        public bool AutoLogin { get; set; } = true;
        public bool DisableGuides { get; set; } = true;
    }

    public override void OnInitializeMelon()
    {
        // Native hosts may leave BaseDirectory empty; the config then lives under the
        // working directory. Resolve that same location before passing it to dispatch.
        var gameRoot = Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "."));
        var path = Path.Combine(gameRoot, "UserData", "private-server.json");
        try
        {
            if (!File.Exists(path))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(path, JsonSerializer.Serialize(new Settings(), new JsonSerializerOptions { WriteIndented = true }));
                MelonLogger.Msg("[PrivateServer] Created disabled config: " + path);
                return;
            }
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path))
                ?? throw new InvalidDataException("Config is null");
            // OF_SF binds its own authenticated game process to a local verification gateway.
            // Return before *all* patches: even disabled Lolo configs used to suppress guides.
            bool explicitLauncher = LoginBackendPolicy.UseExternalLauncher(settings.LoginBackend);
            bool detectedLauncher = LoginBackendPolicy.HasLauncherStartupMarkers(Environment.GetEnvironmentVariable);
            if (explicitLauncher || detectedLauncher)
            {
                _externalLauncher = true;
                if (detectedLauncher) MelonLogger.Msg("[PrivateServer] OF_SF launcher startup markers detected; configured backend suspended for this process.");
                MelonLogger.Msg("[PrivateServer] OF_SF launcher owns login/dispatch/game gateway. Lolo patches are inactive; launch this client through OF_SF Launcher.");
                return;
            }
            var direct = LoginBackendPolicy.IsDirect(settings.LoginBackend);
            if (direct)
            {
                if (!settings.Enabled) { MelonLogger.Msg("[PrivateServer] OFSFDirect disabled."); return; }
                settings.TunnelEnabled = settings.DisableGuides = settings.SandboxGacha = settings.HideErrorOverlay = settings.SkipHotUpdate = false;
                settings.AutoLogin = true;
                // Match the installed HostPlayMode cache; do not depend on the Lolo service.
                _ofsf = new OFSFClient(settings.OFSFEndpoint,
                    Path.Combine(Path.GetDirectoryName(path)!, "ofsf-account.json"),
                    detail => MelonLogger.Warning("[PrivateServer] " + detail),
                    settings.OFSFAutoSelect ? settings.OFSFEndpoints : null);
                _ofsfEndpoint = settings.OFSFAutoSelect ? "OFSF 自动选择最低延迟节点" : new Uri(settings.OFSFEndpoint).GetLeftPart(UriPartial.Authority);
                _accountSetup = new OFSFAccountSetup(Path.Combine(Path.GetDirectoryName(path)!, "ofsf-account.json"), () => _ofsf!.LoginAsync());
                var port = _ofsf.StartGameBridge();
                _dispatch = new OFSFDispatch(gameRoot, port, _ofsf.GetPhotoAsync);
                _dispatch.Start();
                if (_dispatch.RestoredCharacterResources)
                {
                    OFSFResourceConfirm.Install(HarmonyInstance);
                    MelonLogger.Msg("[PrivateServer] Restored character resources active: 7 restored roles, 2 body fixes; resource version " + _dispatch.CurrentVersion + ".");
                }
                else MelonLogger.Warning("[PrivateServer] Hidden character resource overlay is unavailable for this resource edition.");
                settings.BaseUrl = _dispatch.BaseUrl;
                settings.GatewayHost = "127.0.0.1";
                settings.GatewayPort = checked((ushort)port);
                settings.LogPort = 9; // No remote telemetry transport in direct mode.
                MelonLogger.Msg("[PrivateServer] OFSFDirect preparing: local dispatch and verified TLS gateway initialized.");
            }
            if (settings.DisableGuides)
            {
                var guideHarmony = new HarmonyLib.Harmony("OverField.PrivateServer.DisableGuides");
                try { OverField.PrivateServer.DisableGuides.Install(guideHarmony); }
                catch (Exception ex)
                {
                    guideHarmony.UnpatchSelf();
                    MelonLogger.Warning("[PrivateServer] Disable guides unavailable: " + ex.GetType().Name);
                }
            }
            if (!settings.Enabled) { MelonLogger.Msg("[PrivateServer] Disabled in config."); return; }
            if (settings.TunnelEnabled)
            {
                _tunnel = new TunnelClient(settings.TunnelRemote, settings.TunnelKey, text => MelonLogger.Msg("[PrivateServer] " + text));
                _tunnel.Start();
                settings.BaseUrl = "http://127.0.0.1:18081";
                settings.GatewayHost = "127.0.0.1";
                settings.GatewayPort = 11001;
                settings.LogPort = 12001;
            }
            _target = RedirectPolicy.ValidateTarget(settings.BaseUrl);
            if (Uri.CheckHostName(settings.GatewayHost) == UriHostNameType.Unknown || settings.GatewayPort == 0 || settings.LogPort == 0)
                throw new ArgumentException("Invalid local gateway host or port");
            _gatewayHost = settings.GatewayHost;
            _gatewayPort = settings.GatewayPort;
            _logPort = settings.LogPort;
            var prefix = new HarmonyMethod(typeof(PrivateServerMod).GetMethod(nameof(RewriteUrl), BindingFlags.Static | BindingFlags.NonPublic)!);
            int count = 0;
            // Patch the game HTTP entrypoints, and Unity's native SetUrl for other callers.
            foreach (var item in new[] {
                ("Il2Cpp.HttpUtils", "Post"), ("Il2Cpp.HttpUtils", "Get"),
                ("Il2Cpp.HttpUtils", "SendPostRequest"), ("Il2Cpp.HttpUtils", "SendGetRequest"),
                ("Il2Cpp.WebRequestHelper", "WebRequest_get"), ("Il2Cpp.WebRequestHelper", "WebRequest_post"),
                ("UnityEngine.Networking.UnityWebRequest", "set_url"),
                ("UnityEngine.Networking.UnityWebRequest", "SetUrl") })
            {
                var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(item.Item1, false)).FirstOrDefault(t => t != null);
                var methods = type?.GetMethods(BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                    .Where(m => m.Name == item.Item2 && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(string))
                    .ToArray() ?? Array.Empty<MethodInfo>();
                foreach (var method in methods)
                {
                    if (!NativeHookGuard.CanPatch(method))
                    {
                        MelonLogger.Warning($"[PrivateServer] Skipping unavailable native HTTP target: {item.Item1}.{item.Item2}");
                        continue;
                    }
                    MelonLogger.Msg($"[PrivateServer] Installing HTTP hook: {item.Item1}.{item.Item2}");
                    try { HarmonyInstance.Patch(method, prefix: prefix); count++; }
                    catch (Exception e) { MelonLogger.Warning($"[PrivateServer] Patch failed: {item.Item1}.{item.Item2}: {e.GetType().Name}"); }
                }
            }
            if (count == 0) throw new InvalidOperationException("No compatible HTTP methods found; redirection is NOT active.");
            var networkType = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Il2CppInutan.NetworkSystem", false)).FirstOrDefault(t => t != null)
                ?? throw new InvalidOperationException("NetworkSystem missing; gateway routing is NOT active.");
            int tcpHooks = 0;
            foreach (var name in new[] { "SetConnectInfo", "Connect", "SetLogConnectInfo", "ConnectLog" })
            {
                var method = networkType.GetMethod(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance,
                    null, new[] { typeof(string), typeof(ushort) }, null)
                    ?? throw new MissingMethodException(networkType.FullName, name);
                var handler = name.Contains("Log") ? nameof(RewriteLogGateway) : nameof(RewriteGateway);
                NativeHookGuard.RequirePatchable(method);
                MelonLogger.Msg($"[PrivateServer] Installing gateway hook: {networkType.FullName}.{name}");
                HarmonyInstance.Patch(method, prefix: new HarmonyMethod(typeof(PrivateServerMod).GetMethod(handler, BindingFlags.Static | BindingFlags.NonPublic)!));
                tcpHooks++;
            }
            if (direct)
            {
                AutoLogin.Install(HarmonyInstance, () => _accountSetup!.LoginAsync(), _dispatch!.ChannelName);
                DefaultRegionSelection.Install(HarmonyInstance);
                try { OFSFCameraGuard.Install(HarmonyInstance, gameRoot); }
                catch (Exception ex) { MelonLogger.Warning("[PrivateServer] Camera diagnostics unavailable: " + ex.GetType().Name); }
                try { SceneFashionCompatibility.Install(HarmonyInstance); }
                catch (Exception ex) { MelonLogger.Warning("[PrivateServer] Other-player fashion compatibility unavailable: " + ex.GetType().Name); }
                // Do not probe lazy game singletons during startup. Instance getters may create them.
                MelonLogger.Msg("[PrivateServer] OFSFDirect active: " + _dispatch.ChannelName + " (" + _dispatch.ProgramBuild + "); SDK hooks and local dispatch ready.");
            }
            else if (settings.AutoLogin)
                AutoLogin.Install(HarmonyInstance, settings.BaseUrl,
                    Path.Combine(Path.GetDirectoryName(path)!, "private-server-account.json"));
            if (settings.SkipHotUpdate) SkipHotUpdate.Install(HarmonyInstance);
            if (settings.SandboxGacha)
            {
                var gachaHarmony = new HarmonyLib.Harmony("OverField.PrivateServer.SandboxGacha");
                try { SandboxGacha.Install(gachaHarmony); }
                catch (Exception ex)
                {
                    gachaHarmony.UnpatchSelf();
                    MelonLogger.Warning("[PrivateServer] Sandbox gacha patch unavailable: " + ex.Message);
                }
            }
            if (settings.HideErrorOverlay)
            {
                var overlayHarmony = new HarmonyLib.Harmony("OverField.PrivateServer.ErrorOverlay");
                try { ErrorOverlay.Install(overlayHarmony); }
                catch (Exception ex)
                {
                    overlayHarmony.UnpatchSelf();
                    MelonLogger.Warning("[PrivateServer] Error overlay patch unavailable: " + ex.Message);
                }
            }
            MelonLogger.Msg($"[PrivateServer] {tcpHooks} game/log gateway hooks installed: {_gatewayHost}:{_gatewayPort}/{_logPort}");
            MelonLogger.Msg($"[PrivateServer] {count} HTTP hooks installed. Target: {_target.GetLeftPart(UriPartial.Authority)}. Restart game after config changes.");
        }
        catch (Exception e)
        {
            OFSFCameraGuard.Stop();
            AutoLogin.Stop();
            DefaultRegionSelection.Stop();
            HarmonyInstance.UnpatchSelf();
            _tunnel?.Dispose();
            _tunnel = null;
            _dispatch?.Dispose(); _dispatch = null;
            _registrationUi?.Dispose(); _registrationUi = null;
            _accountSetup?.Dispose(); _accountSetup = null;
            _ofsf?.Dispose(); _ofsf = null;
            _target = null;
            _gatewayHost = null;
            MelonLogger.Error("[PrivateServer] Redirect disabled: " + e.Message);
        }
    }

    public override void OnUpdate()
    {
        if (_externalLauncher) return;
        if (_accountSetup?.IsRequested == true && _registrationUi == null)
        {
            if (!_accountSetup.Complete() && _accountSaveRecovery)
            {
                _accountSetup.Cancel();
                MelonLogger.Warning("[PrivateServer] Account was accepted but could not be saved. Save ofsf-account.json manually before retrying; registration is disabled for this session.");
            }
            else if (_accountSetup.IsRequested)
                _registrationUi = new OFSFRegistrationUI(_ofsfEndpoint,
                    async (username, registering) =>
                    {
                        var challenge = await _ofsf!.GetAccountChallengeAsync(username, registering).ConfigureAwait(false);
                        return (challenge.CaptchaId, challenge.ImagePng);
                    },
                    (username, password, id, answer) => _ofsf!.RegisterAndSaveAsync(username, password, id, answer),
                    async (username, password, id, answer) =>
                    {
                        var result = await _ofsf!.LoginAndSaveAsync(username, password, id, answer).ConfigureAwait(false);
                        _accountSetup?.UseFirstLogin(result);
                    });
        }
        _registrationUi?.Tick();
        if (_registrationUi?.RegistrationConfirmed == true) _accountSaveRecovery = true;
        if (_registrationUi?.Completed == true)
        {
            _accountSetup?.Complete();
            _registrationUi.Dispose(); _registrationUi = null;
        }
        else if (_registrationUi?.Cancelled == true)
        {
            _accountSetup?.Cancel();
            _registrationUi.Dispose(); _registrationUi = null;
        }
        AutoLogin.Tick();
        if (_ofsf != null) OFSFCameraGuard.Tick();
    }

    public override void OnGUI()
    {
        if (_externalLauncher) return;
        if (_registrationUi != null) _registrationUi.OnGUI();
        else if (_ofsf != null) OFSFLoginProgressUI.Draw(AutoLogin.ProgressMessage);
    }

    public override void OnDeinitializeMelon()
    {
        if (_externalLauncher) return;
        OFSFCameraGuard.Stop();
        AutoLogin.Stop();
        DefaultRegionSelection.Stop();
        _tunnel?.Dispose();
        _tunnel = null;
        _dispatch?.Dispose(); _dispatch = null;
        _registrationUi?.Dispose(); _registrationUi = null;
        _accountSetup?.Dispose(); _accountSetup = null;
        _ofsf?.Dispose(); _ofsf = null;
    }

    private static void RewriteGateway(ref string __0, ref ushort __1)
    {
        if (_gatewayHost == null) return;
        __0 = _gatewayHost;
        __1 = _gatewayPort;
        MelonLogger.Msg($"[PrivateServer] Game gateway -> {__0}:{__1}");
    }

    private static void RewriteLogGateway(ref string __0, ref ushort __1)
    {
        if (_gatewayHost == null) return;
        __0 = _gatewayHost;
        __1 = _logPort;
        MelonLogger.Msg($"[PrivateServer] Log gateway -> {__0}:{__1}");
    }

    private static void RewriteUrl(ref string __0)
    {
        if (_target == null || !RedirectPolicy.TryRewrite(__0, _target, out var rewritten)) return;
        // Domain only: never print query strings, tokens, passwords or POST bodies.
        var host = new Uri(__0).Host;
        __0 = rewritten;
        MelonLogger.Msg($"[PrivateServer] Redirect {host} -> {_target.GetLeftPart(UriPartial.Authority)}");
    }
}
