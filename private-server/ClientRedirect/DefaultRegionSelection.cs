using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace OverField.PrivateServer;

// Use the game's own confirmed-selection callback. Never guess a dispatch URL or persist one here.
internal static class DefaultRegionSelection
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private static Type? ownerType, selectionType;
    private static PropertyInfo? listProperty, countProperty, itemProperty, callbackProperty, urlProperty, ownerProperty;
    private static MethodInfo? confirm;
    private static bool enabled;

    internal static bool Install(HarmonyLib.Harmony harmony) => Install(harmony, name => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null));
    internal static bool Install(HarmonyLib.Harmony harmony, Func<string, Type?> resolve)
    {
        Stop();
        var panel = resolve("Il2Cpp.UISelectServer");
        var urls = resolve("Il2Cpp.LoginUrls");
        if (panel == null || urls == null) return false;
        try
        {
            ownerType = panel.GetNestedType("__c__DisplayClass2_0", Flags);
            selectionType = panel.GetNestedType("__c__DisplayClass2_1", Flags);
            listProperty = urls.GetProperty("LoginUrlList", Flags);
            countProperty = listProperty?.PropertyType.GetProperty("Count", Flags);
            itemProperty = listProperty?.PropertyType.GetProperty("Item", Flags);
            callbackProperty = ownerType?.GetProperty("callBack", Flags);
            urlProperty = selectionType?.GetProperty("loginUrl", Flags);
            ownerProperty = selectionType?.GetProperty("field_Public___c__DisplayClass2_0_0", Flags);
            confirm = selectionType?.GetMethod("_RefreshServerList_b__1", Flags, null, new[] { typeof(bool) }, null);
            var refresh = panel.GetMethods(Flags).SingleOrDefault(m => m.Name == "RefreshServerList" && m.GetParameters().Length == 2);
            if (ownerType == null || selectionType == null || listProperty == null || countProperty == null || itemProperty == null ||
                callbackProperty?.CanWrite != true || urlProperty?.CanWrite != true || ownerProperty?.CanWrite != true || confirm == null || refresh == null)
                return false;
            NativeHookGuard.RequirePatchable(refresh);
            NativeHookGuard.RequirePatchable(confirm);
            harmony.Patch(refresh, prefix: new HarmonyMethod(typeof(DefaultRegionSelection).GetMethod(nameof(ChooseFirst), BindingFlags.NonPublic | BindingFlags.Static)!));
            enabled = true;
            MelonLogger.Msg("[PrivateServer] Default region: first available entry; selection UI skipped.");
            return true;
        }
        catch (Exception error)
        {
            Stop();
            MelonLogger.Warning("[PrivateServer] Default region hook unavailable (" + (error.InnerException ?? error).GetType().Name + ").");
            return false;
        }
    }

    private static bool ChooseFirst(object? __0, object? __1)
    {
        if (!enabled || __0 == null || __1 == null) return true;
        object selection;
        try
        {
            var list = listProperty!.GetValue(__0);
            if (list == null || Convert.ToInt32(countProperty!.GetValue(list)) < 1) return true;
            var first = itemProperty!.GetValue(list, new object[] { 0 });
            if (first == null) return true;
            var owner = Activator.CreateInstance(ownerType!)!;
            selection = Activator.CreateInstance(selectionType!)!;
            callbackProperty!.SetValue(owner, __1);
            urlProperty!.SetValue(selection, first);
            ownerProperty!.SetValue(selection, owner);
        }
        catch (Exception error)
        {
            MelonLogger.Warning("[PrivateServer] Default region preparation unavailable (" + (error.InnerException ?? error).GetType().Name + ").");
            return true; // Nothing selected yet; preserve stock UI.
        }
        try { confirm!.Invoke(selection, new object[] { true }); }
        catch (Exception error)
        {
            // The native callback may already have completed; never invoke a second callback or selection.
            MelonLogger.Error("[PrivateServer] Default region confirmation failed (" + (error.InnerException ?? error).GetType().Name + ").");
        }
        return false;
    }
    internal static void Stop() => enabled = false;
}
