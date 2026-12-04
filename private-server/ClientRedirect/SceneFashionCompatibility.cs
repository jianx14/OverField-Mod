using System.Reflection;
using HarmonyLib;
using MelonLoader;

namespace OverField.PrivateServer;

// CN 1.1.12 UpdateOtherFashion dereferences OutfitPreset.HideInfo without checking it.
// Restore protobuf's default nested-message values only at that other-player consumer.
internal static class SceneFashionCompatibility
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private static Func<object?, bool>? _repair;
    private static int _repaired;
    internal static void Install(HarmonyLib.Harmony harmony)
        => Install(harmony, name => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name, false)).FirstOrDefault(t => t != null));

    internal static void Install(HarmonyLib.Harmony harmony, Func<string, Type?> resolve)
    {
        var model = resolve("Il2CppInutan.CharacterModel") ?? throw new TypeLoadException("CharacterModel");
        var character = resolve("Il2CppPb.SceneCharacter") ?? throw new TypeLoadException("SceneCharacter");
        var method = model.GetMethod("UpdateOtherFashion", Flags, null, new[] { character }, null)
            ?? throw new MissingMethodException("CharacterModel.UpdateOtherFashion");
        if (method.IsStatic || method.ReturnType != typeof(void)) throw new InvalidOperationException("Unexpected fashion consumer signature");
        var repair = CreateRepair(character);
        NativeHookGuard.RequirePatchable(method);
        // Resolving metadata does not read or construct any game-system singleton.
        _repair = repair; _repaired = 0;
        harmony.Patch(method, prefix: new HarmonyMethod(typeof(SceneFashionCompatibility).GetMethod(nameof(Prefix), BindingFlags.NonPublic | BindingFlags.Static)!));
        MelonLogger.Msg("[PrivateServer] Other-player fashion compatibility installed (missing HideInfo only).");
    }

    internal static Func<object?, bool> CreateRepair(Type character)
    {
        var preset = character.GetProperty("OutfitPreset", Flags) ?? throw new MissingMemberException("SceneCharacter.OutfitPreset");
        var hide = preset.PropertyType.GetProperty("HideInfo", Flags) ?? throw new MissingMemberException("OutfitPreset.HideInfo");
        var ctor = hide.PropertyType.GetConstructor(Type.EmptyTypes) ?? throw new MissingMethodException("OutfitHideInfo constructor");
        if (!preset.CanRead || !hide.CanRead || !hide.CanWrite ||
            hide.PropertyType.GetProperty("HideOrn", Flags)?.PropertyType != typeof(bool) ||
            hide.PropertyType.GetProperty("HideBraid", Flags)?.PropertyType != typeof(bool))
            throw new InvalidOperationException("Unexpected OutfitHideInfo contract");
        return value =>
        {
            if (value == null) return false;
            var outfit = preset.GetValue(value);
            if (outfit == null || hide.GetValue(outfit) != null) return false;
            hide.SetValue(outfit, ctor.Invoke(null));
            return true;
        };
    }

    private static void Prefix(object? __0)
    {
        try
        {
            if (_repair?.Invoke(__0) == true && Interlocked.Increment(ref _repaired) <= 3)
                MelonLogger.Msg("[PrivateServer] SceneFashion: supplied absent HideInfo defaults for other-player fashion.");
        }
        catch (Exception ex)
        {
            // Keep the native consumer and its errors visible. Never replace player/outfit IDs.
            MelonLogger.Warning("[PrivateServer] SceneFashion default message unavailable: " + ex.GetType().Name);
        }
    }
}
