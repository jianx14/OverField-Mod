using Mono.Cecil;
using System.Text.RegularExpressions;
var root=Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,"../../../../../"));
var dll=Path.Combine(root,"libs/Assembly-CSharp.dll");
using var asm=AssemblyDefinition.ReadAssembly(dll);
IEnumerable<TypeDefinition> Walk(IEnumerable<TypeDefinition> ts){foreach(var t in ts){yield return t; foreach(var n in Walk(t.NestedTypes))yield return n;}}
var pattern=args.Length>0?args[0]:"Interact|Seat|Chair|Sit|Near|ActionTip";
var rx=new Regex(pattern,RegexOptions.IgnoreCase);
foreach(var t in Walk(asm.MainModule.Types)) {
 if(args.Contains("--names")){if(rx.IsMatch(t.FullName)) Console.WriteLine(t.FullName);continue;}
 if(!rx.IsMatch(t.FullName))continue;
 Console.WriteLine($"TYPE {t.FullName} : {t.BaseType}");
 foreach(var f in t.Fields.Where(f=>!f.Name.StartsWith("Native")&&!f.Name.StartsWith("__")))Console.WriteLine($" FIELD {f.Attributes} {f.FieldType} {f.Name}"+(f.HasConstant?$" = {f.Constant}":""));
 foreach(var p in t.Properties)Console.WriteLine($" PROP {p.PropertyType} {p.Name}");
 foreach(var m in t.Methods.Where(m=>!m.Name.StartsWith("get_")&&!m.Name.StartsWith("set_")&&!m.Name.StartsWith(".cctor")))Console.WriteLine($" METHOD {m.Attributes} {m.ReturnType} {m.Name}({string.Join(", ",m.Parameters.Select(p=>$"{p.ParameterType} {p.Name}"))})");
}
