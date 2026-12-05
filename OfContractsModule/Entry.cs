using ModLoader;
using mod;

namespace OfContractsModule;

/// <summary>Optional catalog. Unity-facing calls run on the module update thread.</summary>
public sealed class Entry : ILogic
{
    public string Name => "OF_SF 内容目录";
    public string Version => "0.1.0";

    private CancellationTokenSource? lifetime;
    private Task<List<CatalogItem>>? loading;
    private List<CatalogItem> items = new();

    public void OnLoad()
    {
        if (lifetime != null) return;
        lifetime = new CancellationTokenSource();
        MsgUI.i.RegisterCommand("ofcatalog", OnLocalCommand);
        MsgUI.i.RegisterCommand("coord", OnCoordinateCommand);
    }

    public void OnUnload()
    {
        // The published host only has RegisterCommand. Replace its delegate with a runtime-owned
        // no-op so collectible modules can unload and a later version can reclaim the alias.
        MsgUI.i.RegisterCommand("ofcatalog", TextWriter.Null.WriteLine);
        MsgUI.i.RegisterCommand("coord", TextWriter.Null.WriteLine);
        lifetime?.Cancel();
        lifetime?.Dispose();
        lifetime = null;
        // The task owns its HTTP resources; observe errors if it finishes after unload.
        if (loading != null)
            _ = loading.ContinueWith(t => { _ = t.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        loading = null;
        items.Clear();
    }

    public void OnUpdate()
    {
        if (loading == null || !loading.IsCompleted) return;
        var done = loading;
        loading = null;
        try { items = done.GetAwaiter().GetResult(); ListItems(); }
        catch (Exception e) { Log("目录读取失败：" + e.Message); }
    }

    private void OnCoordinateCommand(string[] parts)
    {
        if (lifetime == null) return;
        string? action = parts.Length == 0 ? "coordinates-toggle" : parts.Length == 1
            ? parts[0].ToLowerInvariant() switch
            {
                "on" => "coordinates-on",
                "off" => "coordinates-off",
                _ => null
            } : null;
        if (action == null) { Log("用法：coord 切换显示；coord on 开启；coord off 关闭"); return; }
        InvokeModule("logic_main", action);
    }

    private void OnLocalCommand(string[] parts)
    {
        if (lifetime == null) return;
        if (parts.Length > 0 && parts[0] == "modules")
        {
            ListModules();
            return;
        }
        if (parts.Length > 0 && parts[0] == "module")
        {
            if (parts.Length is 2 or 3) InvokeModule(parts[1], parts.Length == 3 ? parts[2] : "open");
            else Log("ofcatalog module <模块 ID> [动作，默认 open]；ofcatalog modules 查看可用动作");
            return;
        }
        if (parts.Length == 0 || (parts.Length == 1 && parts[0] == "refresh"))
        {
            if (loading != null) { Log("正在读取目录。"); return; }
            if (items.Count > 0 && parts.Length == 0) { ListItems(); return; }
            // Never launch content from the previously selected origin after a refresh.
            items.Clear();
            try
            {
                var settings = LocalSettings.Read();
                loading = RealmCatalog.FetchAsync(settings.Origin, settings.Ca, lifetime.Token);
            }
            catch (Exception e) { Log("读取区服设置失败：" + e.Message); }
            return;
        }
        if (parts.Length != 2 || parts[0] != "open") { Log("ofcatalog | ofcatalog refresh | ofcatalog open <内容 ID>"); return; }
        var item = items.Find(i => i.Id == parts[1]);
        if (item == null) { Log("未找到此内容，请先读取目录。"); return; }
        if (item.Text != null) { Log(item.Title + "\n" + item.Text); return; }

        if (item.Entry != null && RealmCatalog.IsModuleEntry(item.Entry))
        {
            var partsOfEntry = item.Entry.Split('.');
            InvokeModule(partsOfEntry[1], partsOfEntry[2]);
            return;
        }

        var moduleId = item.Entry switch
        {
            "jianx14.chess" => "chinese_chess",
            "jianx14.draw" => "draw_guess",
            _ => null
        };
        if (moduleId != null) InvokeModule(moduleId, "open");
        else Log("未注册的内容入口。");
    }

    private static IReadOnlyDictionary<string, Action>? Actions(string moduleId) =>
        (LogicLoader.Instance.GetModule(moduleId) as IServiceProvider)?.GetService(typeof(IReadOnlyDictionary<string, Action>))
            as IReadOnlyDictionary<string, Action>;

    private static void InvokeModule(string moduleId, string action)
    {
        try
        {
            // Resolve each invocation against the current hot-loaded instance; never retain its delegates.
            var actions = Actions(moduleId);
            if (actions != null && actions.TryGetValue(action, out var run) && run != null) run();
            else Log("此模块尚未加载或未注册对应入口，请安装并启用新版模块。");
        }
        catch (Exception ex) { Log("模块入口执行失败：" + ex.Message); }
    }

    private static void ListModules()
    {
        Log("ofcatalog module <模块 ID> [动作，默认 open]");
        foreach (var module in LogicLoader.Instance.GetAllModules().OrderBy(m => m.Id, StringComparer.Ordinal))
        {
            try
            {
                var actions = Actions(module.Id);
                Log(module.Id + "  " + (actions == null || actions.Count == 0
                    ? "后台模块，无交互入口" : string.Join(" | ", actions.Keys.OrderBy(k => k, StringComparer.Ordinal))));
            }
            catch (Exception ex) { Log(module.Id + "  入口读取失败：" + ex.Message); }
        }
    }

    private void ListItems()
    {
        Log(items.Count == 0 ? "区服目录为空。" : "使用 ofcatalog open <内容 ID> 打开");
        foreach (var item in items) Log(item.Id + "  " + item.Title);
    }

    // The existing console renders Unity rich text. Display remote markup literally.
    private static void Log(string message) => MsgUI.i.Log(message.Replace("<", "＜").Replace(">", "＞"));
}
