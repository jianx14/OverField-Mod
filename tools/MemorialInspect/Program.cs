using System;
using System.Linq;
using Mono.Cecil;
foreach(var file in new[]{"libs/Assembly-CSharp.dll","libs/Assembly-CSharp-firstpass.dll"}){
 using var asm=AssemblyDefinition.ReadAssembly(file);
 foreach(var t in asm.MainModule.Types.Where(t=>args.Any(a=>t.FullName.Contains(a,StringComparison.OrdinalIgnoreCase)))){
 Console.WriteLine("TYPE "+t.FullName+" : "+t.BaseType);
 foreach(var f in t.Fields.Where(f=>!f.Name.StartsWith("Native"))) Console.WriteLine(" F "+f.FieldType+" "+f.Name);
 foreach(var p in t.Properties)Console.WriteLine(" P "+p.PropertyType+" "+p.Name);
 foreach(var m in t.Methods.Where(m=>!m.IsGetter&&!m.IsSetter&&!m.Name.StartsWith("Native")&&!m.IsConstructor))Console.WriteLine(" M "+m);
 }
}
