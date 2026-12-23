using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using MelonLoader;
using ModLoader;
using HarmonyLib;
using mod;

namespace MapHotUpdateModule;

/// <summary>
/// 进入花园时自动准备并激活地图包，离开花园时清理地图并恢复原场景。
/// </summary>
public sealed class Entry : ILogic, IServiceProvider
{
    private MapImportRuntime? _runtime;
    private HarmonyLib.Harmony? _harmony;
    internal static Entry? Current { get; private set; }
    public const string LocalVersionMarker = "use-local-layout-module";

    internal void RunCommand(string command)
    {
        var runtime = _runtime ?? throw new InvalidOperationException("地图模块未就绪");
        switch (command)
        {
            case "replace":
                runtime.BeginLoad();
                Report("已开始替换地图，使用 ~map status 查询进度");
                break;
            case "status":
                Report(runtime.Status);
                break;
            case "rollback":
                runtime.Rollback();
                break;
            case "hide":
                runtime.HideConfigured();
                break;
            case "inspect":
                runtime.Inspect();
                break;
            case "render":
                runtime.RepairRendering();
                break;
            case "goto":
                runtime.GoToMap();
                break;
            default:
                Report("用法：~map replace（加载/替换），~map status（状态），~map rollback（恢复花园），~map hide（隐藏旧场景/非人物NPC），~map inspect（诊断），~map render（修正城市渲染层和材质），~map goto（前往地图锚点）");
                break;
        }
    }
    internal static void Report(string message)
    {
        MelonLogger.Msg("[MapHotUpdate] " + message);
        try { MsgUI.i?.Log("[MapHotUpdate] " + message); }
        catch (Exception ex) { MelonLogger.Warning("[MapHotUpdate] 本地面板反馈失败: " + ex.Message); }
    }

    public string Name => "MapHotUpdateModule";
    public string Version => typeof(Entry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
        .InformationalVersion.Split('+')[0] ?? "1.0.0";

    public object? GetService(Type serviceType) => serviceType == typeof(IReadOnlyDictionary<string, Action>)
        ? new System.Collections.ObjectModel.ReadOnlyDictionary<string, Action>(new Dictionary<string, Action>(StringComparer.Ordinal)
        {
            ["map-load"] = () => _runtime?.BeginLoad(),
            ["map-rollback"] = () => _runtime?.Rollback(),
            ["map-status"] = () => MelonLogger.Msg("[MapHotUpdate] " + (_runtime?.Status ?? "not_loaded")),
        }) : null;

    public void OnLoad()
    {
        if (_runtime != null) return;
        try
        {
            _runtime = new MapImportRuntime();
            _runtime.Start();
            Current = this;
            _harmony = new HarmonyLib.Harmony($"com.local.map_hot_update.{Guid.NewGuid():N}");
            _harmony.PatchAll(typeof(Entry).Assembly);
            MelonLogger.Msg($"[{Name}] 已加载 v{Version}，进入花园时自动加载地图。使用 ~map status 查询状态");
        }
        catch
        {
            OnUnload();
            throw;
        }
    }

    public void OnUpdate() => _runtime?.Update();

    public void OnUnload()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        try { _harmony?.UnpatchSelf(); }
        finally
        {
            _harmony = null;
            try { _runtime?.Dispose(); }
            finally { _runtime = null; }
        }
    }
}

// The installed updater also replaces a newer local DLL when a remote hash differs.
// Opt in only on installations with the local layout module selected. Other module IDs
// and newer remote versions follow the host's normal update policy.
[HarmonyPatch]
internal static class LocalLayoutUpdatePolicy
{
    private static MethodInfo? FindUpdateMethod() => AccessTools.Method(typeof(LogicUpdater), "ProcessModuleAsync",
        new[] { typeof(RemoteModuleInfo) });

    [HarmonyPrepare]
    private static bool Prepare() => FindUpdateMethod()?.ReturnType == typeof(Task<bool>);

    [HarmonyTargetMethod]
    private static MethodBase TargetMethod() => FindUpdateMethod()!;

    [HarmonyPrefix]
    private static bool Prefix(RemoteModuleInfo __0, ref Task<bool> __result)
    {
        var local = Entry.Current;
        if (local == null || __0?.Id != "map_hot_update" || !Version.TryParse(local.Version, out var current) ||
            !Version.TryParse(__0.Version, out var incoming) || incoming > current) return true;

        string directory = Path.GetDirectoryName(LogicUpdater.Instance.GetModuleCachePath("map_hot_update"))!;
        if (!File.Exists(Path.Combine(directory, Entry.LocalVersionMarker))) return true;

        MelonLogger.Msg($"[MapHotUpdate] 保留已选择的本地布局模块 v{local.Version}，远程版本 v{__0.Version}");
        __result = Task.FromResult(false);
        return false;
    }
}

[HarmonyPatch(typeof(TipMsgCore), nameof(TipMsgCore.command))]
internal static class MapCommands
{
    [HarmonyPrefix]
    private static bool Prefix(string name, string msg)
    {
        var entry = Entry.Current;
        if (entry == null || string.IsNullOrWhiteSpace(msg) ||
            TipMsgCore.i == null || name != TipMsgCore.i.mainplayername) return true;

        var parts = msg.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("~map", StringComparison.OrdinalIgnoreCase)) return true;
        var command = parts.Length == 2 ? parts[1].ToLowerInvariant() : "help";
        try { entry.RunCommand(command); }
        catch (Exception ex) { Entry.Report("指令执行失败: " + ex.Message); }
        return false;
    }
}
