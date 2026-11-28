using System.Reflection;
using System.Text.Json;
namespace SkillScan;
public static class Discover {
 public static void Run(string output) {
 var a=AppDomain.CurrentDomain.GetAssemblies().First(a=>a.GetName().Name=="Assembly-CSharp");
 var flags=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly;
 var rows=a.GetTypes().Where(t=>t.Name.Contains("Excel")||t.Name.Contains("Spell")||t.Name.Contains("Config")).Select(t=>new {Type=t.FullName, Props=t.GetProperties(flags).Where(p=>!p.Name.StartsWith("Native")&&(p.Name.Contains("SpellInfo")||p.Name.Contains("SpellPassive")||t.Name.Contains("Excel"))).Select(p=>p.PropertyType+" "+p.Name).ToArray(), Methods=t.Name.Contains("Excel")?t.GetMethods(flags).Where(m=>!m.IsSpecialName).Select(m=>m.ToString()).ToArray():Array.Empty<string>()}).Where(x=>x.Props.Length>0||x.Type!.Contains("Excel")).ToArray();
 File.WriteAllText(output,JsonSerializer.Serialize(rows,new JsonSerializerOptions{WriteIndented=true}));
 }
}
