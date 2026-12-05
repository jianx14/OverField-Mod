using System.Reflection;
using OverField.PrivateServer;
using Mono.Cecil;

int passed=0;
void Check(bool ok,string label){if(!ok)throw new Exception("FAIL "+label);Console.WriteLine("PASS "+label);passed++;}
var flags=BindingFlags.Static|BindingFlags.NonPublic;
bool Prefix() => (bool)typeof(OFSFResourceConfirm).GetMethod("Confirm",flags)!.Invoke(null,null)!;
void Reset(){foreach(var field in typeof(OFSFResourceConfirm).GetFields(flags).Where(f=>!f.IsLiteral))field.SetValue(null,field.FieldType==typeof(bool)?false:null);Il2Cpp.HotUpdateSystem.Current=null;Il2Cpp.HotUpdateSystem.Reads=0;MelonLoader.MelonLogger.Errors.Clear();OverField.PrivateServer.NativeHookGuard.Calls=0;}
Type? Resolve(string name)=>name switch{"Il2Cpp.HotUpdateSystem"=>typeof(Il2Cpp.HotUpdateSystem),"Il2Cpp.UIHotUpdateBoxSystem"=>typeof(Il2Cpp.UIHotUpdateBoxSystem),"Il2Cpp.Callback`1"=>typeof(Il2Cpp.Callback<>),_=>null};
Reset(); Check(Prefix(),"uninstalled prefix preserves UI");
var harmony=new HarmonyLib.Harmony();OFSFResourceConfirm.Install(harmony,Resolve);
Check(harmony.Target?.Name=="ShowMessageBox"&&harmony.Count==1,"installs exactly one dialog prefix");
Check(Il2Cpp.HotUpdateSystem.Reads==0,"installation never reads lazy Instance");
Check(NativeHookGuard.Calls==1,"validates native hook entry before patch");
Check(Prefix(),"not-ready hot update system preserves UI");
var hot=new Il2Cpp.HotUpdateSystem();Il2Cpp.HotUpdateSystem.Current=hot;
Check(Prefix()&&hot.Accepts==0,"zero download plan preserves UI");
hot._totalDownloadCount=-1;Check(Prefix()&&hot.Accepts==0,"negative download count preserves UI");
hot._totalDownloadCount=9;hot._response=Il2Cpp.HotUpdateResponse.Download;Check(Prefix()&&hot.Accepts==0,"existing response preserves UI");
hot._response=Il2Cpp.HotUpdateResponse.None;
Check(!Prefix()&&hot.Accepts==1&&hot.LastArgument&&hot._response==Il2Cpp.HotUpdateResponse.Download,"calls native callback true and skips initial UI");
hot._response=Il2Cpp.HotUpdateResponse.None;Check(Prefix()&&hot.Accepts==1,"success accepts only once");
OFSFResourceConfirm.Install(harmony,Resolve);Check(harmony.Count==1,"repeat install adds no duplicate hook");
Reset();harmony=new();OFSFResourceConfirm.Install(harmony,Resolve);hot=new(){_totalDownloadCount=9,Throw=true};Il2Cpp.HotUpdateSystem.Current=hot;
Check(Prefix()&&hot.Accepts==1,"callback exception preserves native UI");
Check(MelonLoader.MelonLogger.Errors.Any(x=>x.Contains("test native failure")),"callback failure is logged with actual exception");
hot.Throw=false;Check(!Prefix()&&hot.Accepts==2,"failed callback does not mark plan confirmed");
foreach(var missing in new[]{"Il2Cpp.HotUpdateSystem","Il2Cpp.UIHotUpdateBoxSystem","Il2Cpp.Callback`1"})
{Reset();harmony=new();OFSFResourceConfirm.Install(harmony,n=>n==missing?null:Resolve(n));Check(harmony.Count==0&&Prefix(),"missing "+missing+" does not patch");}
foreach(var invalidBox in new[]{typeof(WrongDialog),typeof(AmbiguousDialog)})
{Reset();harmony=new();OFSFResourceConfirm.Install(harmony,n=>n=="Il2Cpp.UIHotUpdateBoxSystem"?invalidBox:Resolve(n));Check(harmony.Count==0,"changed/ambiguous dialog signature does not patch");}
Reset();harmony=new();OFSFResourceConfirm.Install(harmony,n=>n=="Il2Cpp.HotUpdateSystem"?typeof(WrongHot):Resolve(n));Check(harmony.Count==0,"invalid count/response contract does not patch");

// Read generated wrappers as metadata only; never execute Unity or singleton constructors.
string assembly=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../libs/Assembly-CSharp.dll"));
using(var actual=AssemblyDefinition.ReadAssembly(assembly))
{
    var box=actual.MainModule.Types.Single(t=>t.FullName=="Il2Cpp.UIHotUpdateBoxSystem");
    var show=box.Methods.Single(m=>m.Name=="ShowMessageBox"&&m.Parameters.Count==2);
    Check(show.ReturnType.FullName=="System.Void"&&!show.IsStatic&&show.Parameters[0].ParameterType.FullName=="System.String"&&show.Parameters[1].ParameterType.FullName=="Il2Cpp.Callback`1<System.Boolean>","real generated dialog exactly matches string, Callback<bool> contract");
    var hu=actual.MainModule.Types.Single(t=>t.FullName=="Il2Cpp.HotUpdateSystem");
    Check(hu.Methods.Any(m=>m.Name=="_OnHotUpdateFoundUpdateFiles_b__18_0"&&m.Parameters.Count==1&&m.Parameters[0].ParameterType.FullName=="System.Boolean"&&!m.IsStatic&&m.ReturnType.FullName=="System.Void"),"real generated native accept callback matches bool contract");
    Check(hu.Properties.Single(p=>p.Name=="_totalDownloadCount").PropertyType.FullName=="System.Int32","real generated download count matches int contract");
    var responseType=hu.Properties.Single(p=>p.Name=="_response").PropertyType.Resolve();
    Check(responseType.IsEnum && Convert.ToInt32(responseType.Fields.Single(f=>f.Name=="None").Constant)==0 && Convert.ToInt32(responseType.Fields.Single(f=>f.Name=="Download").Constant)==1,"real generated response enum matches None0 Download1 contract");
}
Console.WriteLine($"ALL {passed} CHECKS PASSED");

class WrongDialog{public void ShowMessageBox(string text,Action<bool> cb){}}
class AmbiguousDialog{public void ShowMessageBox(string text,Il2Cpp.Callback<bool> cb){} public void ShowMessageBox(string text,Action<bool> cb){}}
class WrongHot{public static WrongHot? Instance=>null;public long _totalDownloadCount=>9;public int _response=>0;public void _OnHotUpdateFoundUpdateFiles_b__18_0(bool x){}}
namespace Il2Cpp
{
    public delegate void Callback<T>(T value);
    public enum HotUpdateResponse{None=0,Download=1}
    public class HotUpdateSystem
    {
        public static HotUpdateSystem? Current;public static int Reads;
        public static HotUpdateSystem? Instance{get{Reads++;return Current;}}
        public int _totalDownloadCount{get;set;}public HotUpdateResponse _response{get;set;}
        public int Accepts;public bool LastArgument,Throw;
        public void _OnHotUpdateFoundUpdateFiles_b__18_0(bool accept){Accepts++;LastArgument=accept;if(Throw)throw new InvalidOperationException("test native failure");_response=HotUpdateResponse.Download;}
    }
    public class UIHotUpdateBoxSystem{public void ShowMessageBox(string text,Callback<bool> cb){}}
}
namespace HarmonyLib
{
    public class HarmonyMethod{public HarmonyMethod(Type type,string name){}}
    public class Harmony{public int Count;public MethodInfo? Target;public void Patch(MethodInfo target,HarmonyMethod? prefix=null){Count++;Target=target;}}
}
namespace MelonLoader{public static class MelonLogger{public static List<string> Errors=new();public static void Msg(string text){}public static void Error(string text)=>Errors.Add(text);}}
namespace OverField.PrivateServer{internal static class NativeHookGuard{internal static int Calls;internal static void RequirePatchable(MethodInfo m)=>Calls++;}}
