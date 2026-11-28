using System.Reflection;
using System.Text.Json;
namespace SkillScan;
public static class LiveTables {
 const BindingFlags F=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
 public static void Inspect(string output) {
 var ts=AppDomain.CurrentDomain.GetAssemblies().SelectMany(a=>{try{return a.GetTypes();}catch{return Array.Empty<Type>();}}).Where(t=>(t.FullName?.Contains("IExcelSystem")??false)||t.Name=="SpellInfoConfigure"||t.Name=="SpellPassiveConfigure"||t.FullName=="Il2Cpp.ExcelSystem").ToArray();
 var rows=ts.Select(t=>new {Type=t.FullName,Properties=t.GetProperties(F).Select(p=>p.PropertyType+" "+p.Name).ToArray(),Fields=t.GetFields(F).Select(p=>p.FieldType+" "+p.Name).ToArray(),Methods=t.GetMethods(F).Where(m=>!m.IsSpecialName).Select(m=>m.ToString()).ToArray()});
 Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllText(output,JsonSerializer.Serialize(new{Cwd=Environment.CurrentDirectory,Types=rows},new JsonSerializerOptions{WriteIndented=true}));
 }
}
