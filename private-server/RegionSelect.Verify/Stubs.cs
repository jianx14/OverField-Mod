using System.Reflection;
namespace HarmonyLib {
 public class HarmonyMethod { public MethodInfo Method; public HarmonyMethod(MethodInfo m) => Method = m; }
 public class Harmony { public static MethodInfo? Prefix; public void Patch(MethodInfo original, HarmonyMethod prefix) => Prefix = prefix.Method; }
}
namespace MelonLoader { public static class MelonLogger { public static List<string> Logs = new(); public static void Msg(string s) => Logs.Add(s); public static void Warning(string s) => Logs.Add(s); public static void Error(string s) => Logs.Add(s); } }
namespace OverField.PrivateServer { internal static class NativeHookGuard { internal static bool Available = true; internal static int Calls; internal static void RequirePatchable(MethodInfo m) { Calls++; if(!Available) throw new InvalidOperationException("SECRET"); } } }
namespace Il2Cpp {
 public class LoginUrls { public List<LoginUrl?>? LoginUrlList { get; set; } = new(); }
 public class LoginUrl { public string loginUrl {get;set;} = ""; }
 public class UISelectServer {
  public static LoginUrl? Selected; public static int Confirmed; public static bool ThrowAfterCallback;
  public void RefreshServerList(LoginUrls u, Action cb) { }
  public class __c__DisplayClass2_0 { public Action? callBack {get;set;} }
  public class __c__DisplayClass2_1 {
   public LoginUrl? loginUrl {get;set;}
   public __c__DisplayClass2_0? field_Public___c__DisplayClass2_0_0 {get;set;}
   public void _RefreshServerList_b__1(bool accepted) { if(!accepted) throw new Exception(); Selected=loginUrl; Confirmed++; field_Public___c__DisplayClass2_0_0!.callBack!(); if(ThrowAfterCallback) throw new Exception("SECRET"); }
  }
 }
}
