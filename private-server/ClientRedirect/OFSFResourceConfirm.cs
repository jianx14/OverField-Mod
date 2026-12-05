using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace OverField.PrivateServer;

// Matches pinned r30 ChannelLoginMod.PatchRealmResourceConfirm: accept the initial
// native downloader plan, retaining native download/cache/completion and retry UI.
internal static class OFSFResourceConfirm
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.FlattenHierarchy;
    private static PropertyInfo? _instance, _count, _response;
    private static MethodInfo? _accept;
    private static bool _installed, _confirmed, _confirming;

    internal static void Install(HarmonyLib.Harmony harmony) => Install(harmony, name => AppDomain.CurrentDomain.GetAssemblies()
        .Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null));

    // Resolution seam permits contract verification without loading or invoking Unity.
    internal static void Install(HarmonyLib.Harmony harmony, Func<string, Type?> resolve)
    {
        if (_installed) return;
        try
        {
            var hot = resolve("Il2Cpp.HotUpdateSystem") ?? throw new TypeLoadException("HotUpdateSystem");
            var box = resolve("Il2Cpp.UIHotUpdateBoxSystem") ?? throw new TypeLoadException("UIHotUpdateBoxSystem");
            var callback = resolve("Il2Cpp.Callback`1") ?? throw new TypeLoadException("Callback<bool>");
            if (!callback.IsGenericTypeDefinition || callback.GetGenericArguments().Length != 1)
                throw new InvalidOperationException("Callback generic contract changed");
            var callbackBool = callback.MakeGenericType(typeof(bool));
            var instance = hot.GetProperty("Instance", Flags) ?? hot.BaseType?.GetProperty("Instance", Flags);
            var count = hot.GetProperty("_totalDownloadCount", Flags);
            var response = hot.GetProperty("_response", Flags);
            var accept = hot.GetMethod("_OnHotUpdateFoundUpdateFiles_b__18_0", Flags, null, new[] { typeof(bool) }, null);
            var targets = box.GetMethods(Flags).Where(m => m.Name == "ShowMessageBox" && m.GetParameters().Length == 2).ToArray();
            if (instance?.GetMethod?.IsStatic != true || !hot.IsAssignableFrom(instance.PropertyType) ||
                count?.GetMethod == null || count.GetMethod.IsStatic || count.PropertyType != typeof(int) ||
                response?.GetMethod == null || response.GetMethod.IsStatic || !response.PropertyType.IsEnum ||
                Enum.GetUnderlyingType(response.PropertyType) != typeof(int) ||
                !Enum.IsDefined(response.PropertyType, "None") || Convert.ToInt32(Enum.Parse(response.PropertyType, "None")) != 0 ||
                !Enum.IsDefined(response.PropertyType, "Download") || Convert.ToInt32(Enum.Parse(response.PropertyType, "Download")) != 1 ||
                accept == null || accept.IsStatic || accept.ReturnType != typeof(void) || targets.Length != 1)
                throw new InvalidOperationException("Hot update confirmation contract changed");
            var target = targets[0];
            var parameters = target.GetParameters();
            if (target.IsStatic || target.ReturnType != typeof(void) || parameters[0].ParameterType != typeof(string) ||
                parameters[1].ParameterType != callbackBool)
                throw new InvalidOperationException("Hot update dialog signature changed");
            NativeHookGuard.RequirePatchable(target);
            _instance = instance; _count = count; _response = response; _accept = accept;
            harmony.Patch(target, prefix: new HarmonyMethod(typeof(OFSFResourceConfirm), nameof(Confirm)));
            _confirmed = _confirming = false;
            _installed = true;
            MelonLogger.Msg("[PrivateServer] Restored resource confirmation installed (r30 native downloader flow).");
        }
        catch (Exception ex)
        {
            _instance = _count = _response = null; _accept = null;
            MelonLogger.Error("[PrivateServer] Resource confirmation not installed; native dialog retained: " + (ex.InnerException ?? ex));
        }
    }

    private static bool Confirm()
    {
        if (!_installed || _confirmed || _confirming || _instance == null || _count == null || _response == null || _accept == null)
            return true;
        try
        {
            // The hot update system already exists here. Never invoke lazy singleton getters at startup.
            var hot = _instance.GetValue(null);
            if (hot == null) return true;
            var count = (int)_count.GetValue(hot)!;
            if (count <= 0 || Convert.ToInt32(_response.GetValue(hot)) != 0) return true;
            _confirming = true;
            _accept.Invoke(hot, new object[] { true });
            _confirmed = true; // Commit only after the native callback actually returns successfully.
            MelonLogger.Msg($"[PrivateServer] Restored resource update accepted ({count} files); native download continues.");
            return false;
        }
        catch (Exception ex)
        {
            MelonLogger.Error("[PrivateServer] Resource confirmation failed; native dialog retained: " + (ex.InnerException ?? ex));
            return true;
        }
        finally { _confirming = false; }
    }
}
