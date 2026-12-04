using System;
using System.Globalization;
using System.Reflection;
using MelonLoader;

namespace OverField.PrivateServer;

/// <summary>Read-only main-thread snapshots. Never enumerate entities or inspect player identities.</summary>
internal static class SceneDiagnostics
{
    internal const int MaxSamples = 60;
    internal const long IntervalMs = 10_000;
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;
    private static Func<string, Type?>? resolve;
    private static Func<long>? clock;
    private static Action<string>? output;
    private static Type? playerType, sceneType, managerType;
    private static long next;
    private static int samples, ownerThread;

    // Call Start/Tick/Stop on the game's main thread. A fresh Start opens a bounded 10-minute window.
    internal static void Start() => Start(Resolve, () => Environment.TickCount64, text => MelonLogger.Msg(text));

    internal static void Start(Func<string, Type?> resolver, Func<long> monotonicClock, Action<string> sink)
    {
        Stop();
        resolve = resolver; clock = monotonicClock; output = sink;
        ownerThread = Environment.CurrentManagedThreadId;
    }

    internal static void Stop()
    {
        resolve = null; clock = null; output = null;
        playerType = sceneType = managerType = null;
        next = 0; samples = 0; ownerThread = 0;
    }

    internal static void Tick()
    {
        if (clock == null || samples >= MaxSamples || Environment.CurrentManagedThreadId != ownerThread) return;
        long now;
        try { now = clock(); } catch { return; }
        if (samples > 0 && now < next) return;
        // Reserve the slot before any reflection or logging, including failures.
        next = now > long.MaxValue - IntervalMs ? long.MaxValue : now + IntervalMs;
        samples++;
        try
        {
            playerType ??= Find("Il2CppInutan.PlayerSystem");
            sceneType ??= Find("Il2Cpp.SceneSystem");
            managerType ??= Find("Il2CppInutan.ScenesManagerSystem");
            var player = Read(playerType, null, "Instance");
            var scene = Read(sceneType, null, "Instance");
            var manager = Read(managerType, null, "Instance");
            var notice = Read(manager, "_SceneDataNotice");
            var data = Read(notice, "Data");
            // The retained notice is the last applied payload, not a packet receive counter.
            var text = "[PrivateServer] SceneDiagnostics sample=" + samples.ToString(CultureInfo.InvariantCulture)
                + " renderScene=" + Number(Read(scene, "CurrentSceneID"))
                + " entities=" + Count(Read(player, "PlayerEntities"))
                + " otherModels=" + Count(Read(player, "OtherPlayerModels"))
                + " lastNoticeScene=" + Number(Read(data, "SceneId"))
                + " lastNoticeChannel=" + Number(Read(data, "ChannelId"))
                + " lastNoticePlayers=" + Count(Read(data, "Players"));
            try { output?.Invoke(text); } catch { /* Diagnostic sinks cannot interrupt gameplay. */ }
        }
        catch { /* No exception messages: native wrappers can include private data. */ }
    }

    private static Type? Find(string name) { try { return resolve?.Invoke(name); } catch { return null; } }
    private static Type? Resolve(string name)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try { var type = assembly.GetType(name, false); if (type != null) return type; } catch { }
        }
        return null;
    }
    private static object? Read(object? instance, string name) => instance == null ? null : Read(instance.GetType(), instance, name);
    private static object? Read(Type? type, object? instance, string name)
    {
        try
        {
            var property = type?.GetProperty(name, Flags);
            var getter = property?.GetGetMethod(true);
            if (getter == null || property!.GetIndexParameters().Length != 0 || (!getter.IsStatic && instance == null)) return null;
            return property.GetValue(instance);
        }
        catch { return null; }
    }
    private static string Count(object? collection) => Number(Read(collection, "Count"));
    // Only known primitive numeric fields can reach the log. Never call native ToString().
    private static string Number(object? value) => value switch
    {
        int n when n >= 0 => n.ToString(CultureInfo.InvariantCulture),
        uint n => n.ToString(CultureInfo.InvariantCulture),
        _ => "?"
    };
}
