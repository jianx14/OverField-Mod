using Mono.Cecil;
using System.Text.RegularExpressions;
var assembly = AssemblyDefinition.ReadAssembly(args[0]);
var types=assembly.MainModule.Types.SelectMany(Flatten);
var matcher=new Regex(args.Length>1?args[1]:"(Input|Control|Cursor|UIManager|UIMain|Panel)",RegexOptions.IgnoreCase);
foreach(var t in types) {
 if(args.Length>1 && args[1]=="ALL") { foreach(var m in t.Methods.Where(m=>m.IsPublic && (args.Length<3 || Regex.IsMatch(m.Name,args[2],RegexOptions.IgnoreCase)))) Console.WriteLine(m); continue; }
 if(!matcher.IsMatch(t.FullName))continue;
 Console.WriteLine("TYPE "+t.FullName+" : "+t.BaseType);
 if(args.Length>2 && args[2]=="TYPE")continue;
 foreach(var m in t.Methods.Where(m=>m.IsPublic && (args.Length<3 || Regex.IsMatch(m.Name,args[2],RegexOptions.IgnoreCase)))) Console.WriteLine("  "+m);
 foreach(var p in t.Properties.Where(p=>args.Length<3 || Regex.IsMatch(p.Name,args[2],RegexOptions.IgnoreCase)))Console.WriteLine("  PROPERTY "+p);
}
static IEnumerable<TypeDefinition> Flatten(TypeDefinition t){yield return t;foreach(var n in t.NestedTypes)foreach(var d in Flatten(n))yield return d;}
