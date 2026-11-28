using System.Reflection;
using System.Text.Json;
namespace SkillScan;
public static class Export {
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 static Type T(string name)=>AppDomain.CurrentDomain.GetAssemblies().Select(a=>a.GetType(name)).First(t=>t!=null)!;
 static object? Get(object obj,string name)=>obj.GetType().GetProperty(name,F)?.GetValue(obj);
 static List<object> Items(object obj){var n=Convert.ToInt32(Get(obj,"Length")??Get(obj,"Count")??0); var p=obj.GetType().GetProperty("Item"); var list=new List<object>();for(int i=0;i<n;i++)list.Add(p!.GetValue(obj,new object[]{i})!);return list;}
 static Dictionary<string,object?> Scalars(object obj){var d=new Dictionary<string,object?>();foreach(var p in obj.GetType().GetProperties(BindingFlags.Public|BindingFlags.Instance)){if(p.GetIndexParameters().Length>0||p.Name.EndsWith("FieldNumber")||p.Name.StartsWith("_")||p.Name.EndsWith("_")||p.Name is "Pointer" or "ObjectClass" or "WasCollected")continue;if(p.PropertyType.IsPrimitive||p.PropertyType==typeof(string)||p.PropertyType.IsEnum){try{d[p.Name]=p.GetValue(obj);}catch{}}}return d;}
 public static void Run(string output){var report=new Dictionary<string,object?> { ["ScannedAtUtc"]=DateTime.UtcNow.ToString("O"),["Source"]="Current running client static configuration arrays",["Cwd"]=Environment.CurrentDirectory };try{foreach(var entry in new[]{("Active","Il2CppProtocol.SpellConfigureManager","SpellInfo"),("Passive","Il2CppProtocol.PassiveSpellConfigureManager","SpellPassive")}){var arr=T(entry.Item2).GetProperty(entry.Item3,F)!.GetValue(null)!;var rows=new List<object>();foreach(var obj in Items(arr)){var row=Scalars(obj);var levels=Get(obj,"SpellConfigureItems");if(levels!=null)row["Levels"]=Items(levels).Select(Scalars).ToArray();rows.Add(row);}report[entry.Item1]=rows;}report["Success"]=true;}catch(Exception ex){report["Error"]=ex.ToString();report["Success"]=false;}Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllText(output,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));}
}
