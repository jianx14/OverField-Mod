using System.Collections;
using Mono.Cecil;
using OverField.PrivateServer;

internal static class Program
{
    static int checks;
    static long now;
    static readonly List<string> logs = new();
    static void Check(bool ok, string label) { if (!ok) throw new Exception("FAIL " + label); checks++; Console.WriteLine("PASS " + label); }
    static Type? Resolve(string name) => typeof(Program).Assembly.GetType(name);
    static void Start() => SceneDiagnostics.Start(Resolve, () => now, logs.Add);
    static void ActualContracts()
    {
        using var assembly = AssemblyDefinition.ReadAssembly(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../libs/Assembly-CSharp.dll")));
        var module = assembly.MainModule;
        void Property(string type, string name, string expected) {
            var p = module.GetType(type).Properties.Single(p => p.Name == name);
            Check(p.GetMethod != null && p.PropertyType.FullName == expected, "actual Interop " + type + "." + name);
        }
        Property("Il2CppInutan.PlayerSystem", "PlayerEntities", "Il2CppSystem.Collections.Generic.Dictionary`2<System.Int64,Il2CppInutan.PlayerEntity>");
        Property("Il2CppInutan.PlayerSystem", "OtherPlayerModels", "Il2CppSystem.Collections.Generic.Dictionary`2<System.Int64,Il2CppInutan.OtherPlayerModel>");
        Property("Il2Cpp.SceneSystem", "CurrentSceneID", "System.Int32");
        Property("Il2CppInutan.ScenesManagerSystem", "_SceneDataNotice", "Il2CppPb.SceneDataNotice");
        Property("Il2CppPb.SceneDataNotice", "Data", "Il2CppPb.SceneData");
        Property("Il2CppPb.SceneData", "SceneId", "System.UInt32");
        Property("Il2CppPb.SceneData", "ChannelId", "System.UInt32");
        Property("Il2CppPb.SceneData", "Players", "Il2CppGoogle.Protobuf.Collections.RepeatedField`1<Il2CppPb.ScenePlayer>");
        foreach(var name in new[]{"Il2CppInutan.PlayerSystem","Il2Cpp.SceneSystem","Il2CppInutan.ScenesManagerSystem"}) {
            var b = (GenericInstanceType)module.GetType(name).BaseType;
            Check(module.GetType(b.ElementType.FullName).Properties.Any(p=>p.Name=="Instance" && p.GetMethod.IsStatic), "actual inherited singleton " + name);
        }
    }
    static int Main()
    {
        try
        {
            ActualContracts();
            PacketTests.Run(Check);
            Il2Cpp.SceneSystem.Current = new();
            Il2CppInutan.ScenesManagerSystem.Current = new();
            var player = Il2CppInutan.PlayerSystem.Current;
            var entities = player.Entities; var models = player.Models;
            now = 0; Start(); SceneDiagnostics.Tick();
            Check(logs.Single() == "[PrivateServer] SceneDiagnostics sample=1 renderScene=15 entities=2 otherModels=1 lastNoticeScene=15 lastNoticeChannel=4 lastNoticePlayers=2", "snapshot contains only allowlisted scene numbers and counts");
            for(int i=0;i<100;i++) SceneDiagnostics.Tick();
            now=9999; SceneDiagnostics.Tick(); Check(logs.Count==1 && entities.Reads==1, "ten-second throttle also avoids repeated native reads");
            now=10000; SceneDiagnostics.Tick(); Check(logs.Count==2, "sample exactly at ten seconds");
            Check(ReferenceEquals(entities,player.Entities) && ReferenceEquals(models,player.Models) && entities.Sentinel=="SECRET-player-id-nickname-ticket-chat" && entities.Enumerations==0 && models.Enumerations==0, "registries retain identity and contents without enumeration");
            var before=entities.Reads; now+=10000; Task.Run(SceneDiagnostics.Tick).GetAwaiter().GetResult();
            Check(logs.Count==2 && entities.Reads==before, "off-thread tick never reads Unity state");
            SceneDiagnostics.Tick(); Check(logs.Count==3, "main thread resumes after ignored worker tick");
            entities.Fail=true; now+=10000; SceneDiagnostics.Tick();
            Check(logs.Last().Contains("entities=? otherModels=1") && !logs.Any(s=>s.Contains("SECRET")), "native getter failure is isolated and messages remain private");
            entities.Fail=false; player.BadValue=true; now+=10000; SceneDiagnostics.Tick();
            Check(logs.Last().Contains("entities=?") && !logs.Any(s=>s.Contains("SECRET")), "unexpected value never calls ToString");
            player.BadValue=false; Il2CppInutan.ScenesManagerSystem.Current!._SceneDataNotice=null;
            now+=10000; SceneDiagnostics.Tick(); Check(logs.Last().EndsWith("lastNoticeScene=? lastNoticeChannel=? lastNoticePlayers=?"), "missing last notice reports unknown rather than zero");
            Il2CppInutan.PlayerSystem.Missing=true; now+=10000; SceneDiagnostics.Tick(); Check(logs.Last().Contains("entities=? otherModels=?"), "missing singleton degrades safely"); Il2CppInutan.PlayerSystem.Missing=false;
            while(logs.Count<SceneDiagnostics.MaxSamples) { now+=10000; SceneDiagnostics.Tick(); }
            before=entities.Reads; now+=10000; SceneDiagnostics.Tick(); Check(logs.Count==60 && entities.Reads==before, "session budget caps logs and native work at sixty samples");
            SceneDiagnostics.Stop(); now+=10000; SceneDiagnostics.Tick(); Check(logs.Count==60, "Stop disables sampling");
            logs.Clear(); now=0; SceneDiagnostics.Start(_=>throw new Exception("SECRET"),()=>now,logs.Add); SceneDiagnostics.Tick();
            Check(logs.Single().Contains("renderScene=? entities=?"), "resolver failure emits only unavailable state");
            SceneDiagnostics.Stop(); logs.Clear(); SceneDiagnostics.Start(Resolve,()=>throw new Exception("SECRET"),logs.Add); SceneDiagnostics.Tick(); Check(logs.Count==0, "clock failure never escapes or logs exception details");
            SceneDiagnostics.Start(Resolve,()=>now,_=>throw new Exception("SECRET")); SceneDiagnostics.Tick(); Check(true,"logger failure cannot interrupt gameplay");
            SceneDiagnostics.Stop(); Start(); SceneDiagnostics.Tick(); Check(logs.Count==1,"fresh Start resets sample budget and timer");
            SceneDiagnostics.Stop(); Console.WriteLine($"{checks} checks passed"); return 0;
        }
        catch(Exception ex) { Console.Error.WriteLine(ex); return 1; }
    }
}
internal sealed class CountOnly : IEnumerable
{
    public int Reads, Enumerations;
    public bool Fail;
    readonly int count;
    public string Sentinel => "SECRET-player-id-nickname-ticket-chat";
    public CountOnly(int n) => count=n;
    public int Count { get { Reads++; if(Fail) throw new Exception("SECRET"); return count; } }
    public IEnumerator GetEnumerator() { Enumerations++; throw new Exception("SECRET enumeration"); }
    public override string ToString() => throw new Exception("SECRET ToString");
}
namespace MelonLoader { internal static class MelonLogger { public static void Msg(string text) => throw new Exception("Unexpected production logger"); } }
namespace Il2Cpp {
    internal class Singleton<T> where T: class { public static T? Current; public static T? Instance => Current; }
    internal class SceneSystem : Singleton<SceneSystem> {
        static SceneSystem() { Current=new(); }
        public int CurrentSceneID => 15;
    }
}
namespace Il2CppInutan {
    internal class PlayerSystem {
        public static PlayerSystem Current=new(); public static bool Missing;
        public static PlayerSystem? Instance => Missing ? null : Current;
        public CountOnly Entities=new(2), Models=new(1); public bool BadValue;
        public object PlayerEntities => BadValue ? new PrivateValue() : Entities;
        public object OtherPlayerModels => Models;
        sealed class PrivateValue { public object Count => this; public override string ToString()=>throw new Exception("SECRET"); }
    }
    internal class ScenesManagerSystem : Il2Cpp.Singleton<ScenesManagerSystem> {
        static ScenesManagerSystem() { Current=new(); }
        public Il2CppPb.SceneDataNotice? _SceneDataNotice { get; set; }=new();
    }
}
namespace Il2CppPb {
    internal class SceneDataNotice { public SceneData Data { get; }=new(); }
    internal class SceneData { public uint SceneId=>15; public uint ChannelId=>4; public CountOnly Players { get; }=new(2); }
}
