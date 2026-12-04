using System;
using System.IO;
using System.Linq;
using HarmonyLib;
using MelonLoader;
using ModLoader;
using mod;
using UnityEngine;

namespace MemorialPlacementModule;

public sealed class Entry : ILogic
{
    private MemorialRuntime? _runtime;
    private HarmonyLib.Harmony? _harmony;
    internal static Entry? Current { get; private set; }
    public string Name => "MemorialPlacementModule";
    public string Version => "1.0.2";
    public void OnLoad()
    {
        if (_runtime != null) return;
        try
        {
            var endpoints = LogicUpdater.Instance.ServerEndpoints?.ToArray() ?? Array.Empty<string>();
            var cache = Path.Combine(Path.GetDirectoryName(Application.dataPath)!, "UserData", "MemorialPlacement", "cache");
            var resources = new MemorialResources(endpoints, cache);
            _runtime = new MemorialRuntime(Report, resources.PrepareAsync);
            Current = this;
            _harmony = new HarmonyLib.Harmony("com.local.memorial_placement." + Guid.NewGuid().ToString("N"));
            _harmony.PatchAll(typeof(Entry).Assembly);
            _runtime.Start();
            Report("已加载 v" + Version + "；自动读取 " + MemorialResources.ConfigPath + "；~memorial status/reload");
        }
        catch { OnUnload(); throw; }
    }
    public void OnUpdate() => _runtime?.Update();
    public void OnUnload()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        try { _harmony?.UnpatchSelf(); }
        finally { _harmony = null; try { _runtime?.Dispose(); } finally { _runtime = null; } }
    }
    internal void Command(string verb)
    {
        switch (verb)
        {
            case "status": Report(_runtime?.Status ?? "unloaded"); break;
            case "reload": _runtime?.Reload(); Report("已重新开始下载配置/校验资源"); break;
            default: Report("用法：~memorial status / ~memorial reload"); break;
        }
    }
    internal static void Report(string text)
    {
        MelonLogger.Msg("[MemorialPlacement] " + text);
        try { MsgUI.i?.Log("[MemorialPlacement] " + text); }
        catch (Exception ex) { MelonLogger.Warning("[MemorialPlacement] UI反馈失败：" + ex.Message); }
    }
}
[HarmonyPatch(typeof(TipMsgCore), nameof(TipMsgCore.command))]
internal static class MemorialCommands
{
    [HarmonyPrefix]
    private static bool Prefix(string name, string msg)
    {
        var entry = Entry.Current;
        if (entry == null || string.IsNullOrWhiteSpace(msg) || TipMsgCore.i == null || name != TipMsgCore.i.mainplayername) return true;
        var parts = msg.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || !parts[0].Equals("~memorial", StringComparison.OrdinalIgnoreCase)) return true;
        try { entry.Command(parts.Length == 2 ? parts[1].ToLowerInvariant() : "help"); }
        catch (Exception ex) { Entry.Report("指令失败：" + ex.Message); }
        return false;
    }
}
