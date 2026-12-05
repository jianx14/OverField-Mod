
using MelonLoader;
using ModLoader;
using System;
using System.Reflection;
using Logic;
using Logic.管理器;
using System.Collections.Generic;
using System.Collections.ObjectModel;
namespace Logic_v2   // ★ 命名空间带版本号，避免类型冲突
{
    public class Entry : ILogic, IServiceProvider
    {
        // The host invokes these actions on the Unity main thread. No cross-module type dependency.
        private readonly IReadOnlyDictionary<string, Action> _actions =
            new ReadOnlyDictionary<string, Action>(new Dictionary<string, Action>(StringComparer.Ordinal)
            {
                ["coordinates-toggle"] = () => CoordinateDisplaySystem.SetVisible(!CoordinateDisplaySystem.IsVisible),
                ["coordinates-on"] = () => CoordinateDisplaySystem.SetVisible(true),
                ["coordinates-off"] = () => CoordinateDisplaySystem.SetVisible(false),
                ["orbit-start"] = CameraOrbitSystem.StartSystem,
                ["orbit-stop"] = CameraOrbitSystem.StopSystem,
                ["orbit-play"] = () => CameraOrbitSystem.ExecuteCommand("mj play"),
                ["orbit-pause"] = () => CameraOrbitSystem.ExecuteCommand("mj pause"),
                ["shot-prepare"] = CameraOrbitSystem.PrepareShot,
                ["shot-play"] = CameraOrbitSystem.PlayShot,
                ["shot-pause"] = CameraOrbitSystem.PauseShot,
                ["shot-stop"] = CameraOrbitSystem.StopShot,
                ["camera-control-on"] = () => CameraOrbitSystem.SetEditorCameraControl(true),
                ["camera-control-off"] = () => CameraOrbitSystem.SetEditorCameraControl(false),
                ["orbit-tracks-on"] = () => CameraOrbitSystem.SetEditorTrackVisibility(true),
                ["orbit-tracks-off"] = () => CameraOrbitSystem.SetEditorTrackVisibility(false),
                ["camera-look-on"] = () => CameraOrbitSystem.SetEditorLookAtPlayer(true),
                ["camera-look-off"] = () => CameraOrbitSystem.SetEditorLookAtPlayer(false),
                ["shot-clean-on"] = () => CameraOrbitSystem.ExecuteCommand("mj clean on"),
                ["shot-clean-off"] = () => CameraOrbitSystem.ExecuteCommand("mj clean off"),
                ["portal-start"] = () => { if (!PortalSystem.IsActive) PortalSystem.Init(); },
                ["portal-stop"] = PortalSystem.Stop,
                ["fishing-start"] = AotuFishing.startFishing,
                ["fishing-stop"] = AotuFishing.StopFishing,
                ["command-panel-on"] = CommandPanelSystem.StartSystem,
                ["command-panel-off"] = CommandPanelSystem.StopSystem,
                ["image-close"] = ImageViewerManager.CloseImage,
                ["teleport-to-player"] = () => ColockFiander.Instance.tp(),
                ["api-start"] = () => AIControlServer.Start(8080),
                ["api-stop"] = AIControlServer.Stop,
                ["drone-on"] = () => InvokeHostController("mod.DroneFlyController", "StartFlying"),
                ["drone-off"] = () => InvokeHostController("mod.DroneFlyController", "StopFlying"),
                ["custom-camera-on"] = () => SetHostCamera(true),
                ["custom-camera-off"] = () => SetHostCamera(false)
            });

        public object GetService(Type serviceType) =>
            serviceType == typeof(IReadOnlyDictionary<string, Action>) ? _actions : null;

        private static void InvokeHostController(string typeName, string method)
        {
            var type = typeof(mod.TipMsgCore).Assembly.GetType(typeName, true);
            var instance = type.GetProperty("Instance").GetValue(null);
            var action = type.GetMethod(method, Type.EmptyTypes)
                ?? throw new MissingMethodException(typeName, method);
            action.Invoke(instance, null);
        }

        private static void SetHostCamera(bool enabled)
        {
            // Keep compatibility with hosts predating the explicit Start/Stop API.
            var type = typeof(mod.TipMsgCore).Assembly.GetType("mod.tool.CustomCameraController", true);
            var instance = type.GetProperty("Instance").GetValue(null);
            var action = type.GetMethod(enabled ? "Start" : "Stop", Type.EmptyTypes);
            if (action != null) { action.Invoke(instance, null); return; }
            if ((bool)type.GetProperty("IsActive").GetValue(instance) == enabled) return;
            if (enabled)
            {
                var player = mod.TipMsgCore.i?.mainplayer;
                if (player == null) throw new InvalidOperationException("玩家尚未初始化");
                type.GetField("Target").SetValue(instance, player.transform);
            }
            type.GetMethod("Toggle", Type.EmptyTypes).Invoke(instance, null);
        }

        public string Name => "ex_mod";
        public string Version =>
        System.Reflection.Assembly.GetExecutingAssembly()
        .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>()
        ?.InformationalVersion ?? "0.0.0";
        // ★ 每次热重载都新建一个 Harmony 实例，ID 带 Guid 保证唯一
        private HarmonyLib.Harmony _harmony;
        private Logic.Network.BusinessNetworkRuntime _network;

        private void ReleaseNetwork()
        {
            var network = _network;
            _network = null;
            if (network == null) return;
            try { mod.st.NetChater.Instance.DetachRuntime(network); }
            finally { network.Dispose(); }
        }

        public void OnLoad()
        {
            try
            {
                _network = new Logic.Network.BusinessNetworkRuntime();
                mod.st.NetChater.Instance.AttachRuntime(_network);
                Logic.Network.AI.DeepSeekModule.Start();
            MelonLogger.Msg($"[{Name}] OnLoad v{Version}");

            // ★ 用唯一 ID，避免和旧 ALC 里的旧补丁冲突
            string harmonyId = $"com.you.logic_main.{Guid.NewGuid():N}";
            _harmony = new HarmonyLib.Harmony(harmonyId);

            try
            {
                // 方式 A：自动扫描本程序集里所有 [HarmonyPatch] 类
                _harmony.PatchAll(Assembly.GetExecutingAssembly());
                MelonLogger.Msg($"[{Name}] ✓ PatchAll 完成");
            }
            catch (Exception ex)
            {
                MelonLogger.Error($"[{Name}] PatchAll 失败: {ex.Message}\n{ex.StackTrace}");
            }

            // 方式 B：手动指定（当自动扫描不生效时用）
            // PatchManually();

            MelonLogger.Msg($"[{Name}] OnLoad 完成");
            MainCore.i.start();
            }
            catch
            {
                try { _harmony?.UnpatchSelf(); }
                finally
                {
                    _harmony = null;
                    try { Logic.Network.AI.DeepSeekModule.Stop(); }
                    finally { ReleaseNetwork(); }
                }
                throw;
            }
        }

        // ============================================================
        //  OnUpdate：每帧逻辑
        // ============================================================
        public void OnUpdate()
        {
            // Keep HTTP dispatch ahead of manager updates that may throw.
            Logic.Network.AI.DeepSeekModule.Tick();
            AIControlServer.Tick();
            // 每帧要跑的逻辑放这
            MainCore.i.update();
        }

        // ============================================================
        //  OnUnload：撤销补丁（★ 必须做）
        // ============================================================
        public void OnUnload()
        {
            try
            {
            AIControlServer.Stop();
            MelonLogger.Msg($"[{Name}] OnUnload 开始");

            try
            {
                // ★ 撤销本 Harmony 实例的所有补丁
                _harmony?.UnpatchSelf();
                MelonLogger.Msg($"[{Name}] ✓ UnpatchSelf 完成");
            }
            catch (Exception ex)
            {
                MelonLogger.Warning($"[{Name}] UnpatchSelf 异常: {ex.Message}");
            }
            finally
            {
                _harmony = null;
            }

            MelonLogger.Msg($"[{Name}] OnUnload 完成");
            MainCore.i.OnUnload();
            }
            finally
            {
                try { Logic.Network.AI.DeepSeekModule.Stop(); }
                finally { ReleaseNetwork(); }
            }
        }
    
    }
   
}