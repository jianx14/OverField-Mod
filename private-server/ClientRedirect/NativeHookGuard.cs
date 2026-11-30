using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes;

namespace OverField.PrivateServer;

/// <summary>Rejects generated wrappers whose metadata or native entry cannot be resolved before Harmony sees them.</summary>
internal static class NativeHookGuard
{
    internal static bool CanPatch(MethodInfo method)
        => CanPatch(method, ResolvePointerField, Marshal.ReadIntPtr);

    internal static void RequirePatchable(MethodInfo method)
    {
        if (!CanPatch(method))
            throw new InvalidOperationException("Required hook has no validated native method entry: " +
                (method?.DeclaringType?.FullName ?? "<unknown>") + "." + (method?.Name ?? "<unknown>") + ".");
    }

    // Tests supply a metadata-field resolver and a pointer reader: no fake address is dereferenced.
    internal static bool CanPatch(MethodInfo method, Func<MethodInfo, FieldInfo?> pointerField, Func<IntPtr, IntPtr> readNativeEntry)
    {
        if (method == null || method.DeclaringType == null || method.IsAbstract || method.ContainsGenericParameters)
            return false;
        if (!typeof(Il2CppObjectBase).IsAssignableFrom(method.DeclaringType))
            return true; // Ordinary managed verification targets do not have IL2CPP metadata fields.
        try
        {
            var field = pointerField(method);
            if (field == null || !field.IsStatic || field.FieldType != typeof(IntPtr) ||
                field.Name.Contains("_Abstract_", StringComparison.Ordinal))
                return false;
            // The generated field contains an Il2CppMethodInfo*, NOT the executable entry.
            // All MethodInfo layouts shipped with this runtime place MethodPointer first.
            // Reading the first pointer must succeed and yield nonzero before any detour is attempted.
            var info = (IntPtr)field.GetValue(null)!;
            return info != IntPtr.Zero && readNativeEntry(info) != IntPtr.Zero;
        }
        catch (Exception)
        {
            // Resolver errors, type initialization failures and pointer reader errors all fail closed.
            return false;
        }
    }

    private static FieldInfo? ResolvePointerField(MethodInfo method)
    {
        // The public resolver lives in Common, a runtime dependency. Reflect it so consumers only
        // need their existing Runtime reference, and a changed/missing API simply disables the hook.
        var common = Assembly.Load("Il2CppInterop.Common");
        var resolver = common.GetType("Il2CppInterop.Common.Il2CppInteropUtils", false)?
            .GetMethod("GetIl2CppMethodInfoPointerFieldForGeneratedMethod", BindingFlags.Public | BindingFlags.Static,
                null, new[] { typeof(MethodBase) }, null);
        return resolver?.Invoke(null, new object[] { method }) as FieldInfo;
    }
}
