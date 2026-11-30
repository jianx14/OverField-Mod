using System.Reflection;
using System.Runtime.InteropServices;
using Il2CppInterop.Runtime.InteropTypes;
using Mono.Cecil;
using Mono.Cecil.Cil;
using OverField.PrivateServer;

int checks = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL " + label); checks++; Console.WriteLine("PASS " + label); }
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
using (var common = AssemblyDefinition.ReadAssembly(Path.Combine(root, "libs/Il2CppInterop.Common.dll")))
{
    var resolver = common.MainModule.Types.Single(t => t.FullName == "Il2CppInterop.Common.Il2CppInteropUtils")
        .Methods.Single(m => m.Name == "GetIl2CppMethodInfoPointerFieldForGeneratedMethod");
    Check(resolver.IsPublic && resolver.IsStatic && resolver.Parameters.Count == 1 &&
        resolver.Parameters[0].ParameterType.FullName == "System.Reflection.MethodBase" &&
        resolver.ReturnType.FullName == "System.Reflection.FieldInfo", "Cecil: public Common resolver(MethodBase) -> FieldInfo");
}
using (var runtime = AssemblyDefinition.ReadAssembly(Path.Combine(root, "libs/Il2CppInterop.Runtime.dll")))
{
    Check(runtime.MainModule.AssemblyReferences.Any(a => a.Name == "Il2CppInterop.Common"), "Cecil: Runtime depends on Common");
    var getters = runtime.MainModule.Types.SelectMany(Flatten).SelectMany(t => t.Methods)
        .Where(m => m.Name == "get_MethodPointer" && m.HasBody).ToArray();
    Check(getters.Length == 7, "Cecil: seven shipped MethodInfo native layouts");
    foreach (var getter in getters)
    {
        var reference = getter.Body.Instructions.Where(i => i.OpCode.Code == Code.Ldflda).Select(i => i.Operand).OfType<FieldReference>().Single();
        var field = reference.Resolve();
        Check(field.DeclaringType.Fields[0] == field, "Cecil: native entry is first pointer in " + getter.DeclaringType.DeclaringType.Name);
    }
}
var managed = typeof(ManagedFixture).GetMethod(nameof(ManagedFixture.Target))!;
var generated = typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.Target))!;
FieldInfo Field(string name) => typeof(GeneratedFixture).GetField(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static)!;
var pointer = Field(nameof(GeneratedFixture.NativeMethodInfoPtr_Target));
var zero = Field(nameof(GeneratedFixture.NativeMethodInfoPtr_ZeroTarget));
var abstractField = Field(nameof(GeneratedFixture.NativeMethodInfoPtr_Public_Abstract_Virtual_New_Target));
int reads = 0;
Check(NativeHookGuard.CanPatch(managed), "ordinary managed method accepted by production API");
Check(NativeHookGuard.CanPatch(managed, _ => throw new Exception(), _ => throw new Exception()), "managed method never uses interop resolver or reader");
NativeHookGuard.RequirePatchable(managed);
Check(true, "managed RequirePatchable returns");
Check(!NativeHookGuard.CanPatch(null!), "null MethodInfo rejected");
Check(!NativeHookGuard.CanPatch(generated, _ => null, _ => throw new Exception()), "generated missing field rejected without read");
Check(!NativeHookGuard.CanPatch(generated, _ => zero, p => { reads++; return (IntPtr)99; }) && reads == 0, "null metadata rejected without native read");
Check(!NativeHookGuard.CanPatch(generated, _ => pointer, p => { reads++; Check(p == (IntPtr)123, "reader receives metadata pointer"); return IntPtr.Zero; }) && reads == 1, "nonzero metadata with null native entry rejected");
Check(NativeHookGuard.CanPatch(generated, _ => pointer, p => (IntPtr)456), "positive native sentinel accepted without native dereference");
Check(!NativeHookGuard.CanPatch(generated, _ => pointer, _ => throw new InvalidOperationException("do not leak")), "native reader error rejected");
Check(!NativeHookGuard.CanPatch(generated, _ => throw new InvalidOperationException("do not leak"), _ => (IntPtr)456), "field resolver error rejected");
Check(!NativeHookGuard.CanPatch(generated, _ => abstractField, _ => throw new Exception()), "abstract native wrapper marker rejected before read");
Check(!NativeHookGuard.CanPatch(generated, _ => Field(nameof(GeneratedFixture.WrongType)), _ => throw new Exception()), "wrong field type rejected");
Check(!NativeHookGuard.CanPatch(generated, _ => Field(nameof(GeneratedFixture.InstancePointer)), _ => throw new Exception()), "instance field rejected");
Check(!NativeHookGuard.CanPatch(generated, _ => typeof(ThrowingFields).GetField(nameof(ThrowingFields.Pointer)), _ => throw new Exception()), "field type initializer failure rejected");
Check(!NativeHookGuard.CanPatch(typeof(AbstractGenerated).GetMethod(nameof(AbstractGenerated.Target))!, _ => pointer, _ => (IntPtr)456), "managed abstract interop declaration rejected");
Check(!NativeHookGuard.CanPatch(typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.Generic))!, _ => pointer, _ => (IntPtr)456), "open generic interop declaration rejected");
var inherited = typeof(DerivedGenerated).GetMethod(nameof(GeneratedFixture.NativeAbstractTarget))!;
Check(inherited.DeclaringType == typeof(GeneratedFixture) && !NativeHookGuard.CanPatch(inherited, _ => abstractField, _ => throw new Exception()), "inherited wrapper uses abstract declaring-field marker and is rejected");
var actualResolver = Assembly.Load("Il2CppInterop.Common").GetType("Il2CppInterop.Common.Il2CppInteropUtils")!
    .GetMethod("GetIl2CppMethodInfoPointerFieldForGeneratedMethod", new[] { typeof(MethodBase) })!;
Check(actualResolver.Invoke(null, new object[] { typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.ZeroTarget))! }) is FieldInfo f && f.Name == zero.Name,
    "actual Common resolver locates zero metadata field in wrapper IL");
Check(!NativeHookGuard.CanPatch(inherited), "production resolver rejects inherited abstract marker without dereferencing nonzero metadata");
// Actual Common resolver is used here, but no nonzero metadata address is available to dereference.
Check(!NativeHookGuard.CanPatch(typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.Unresolved))!), "production generated method without pointer field fails safely");
Check(!NativeHookGuard.CanPatch(typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.ZeroTarget))!), "production resolver with zero metadata fails safely");
try { NativeHookGuard.RequirePatchable(typeof(GeneratedFixture).GetMethod(nameof(GeneratedFixture.Unresolved))!); throw new Exception("required hook unexpectedly passed"); }
catch (InvalidOperationException e) { Check(e.Message == "Required hook has no validated native method entry: GeneratedFixture.Unresolved.", "required hook failure identifies declaring type/method without raw exception"); }
Console.WriteLine($"PASS {checks} checks; no Harmony/native hooks invoked; synthetic addresses use injected readers only.");
static IEnumerable<TypeDefinition> Flatten(TypeDefinition t) { yield return t; foreach(var n in t.NestedTypes.SelectMany(Flatten)) yield return n; }

public class ManagedFixture { public static void Target() { } }
public class GeneratedFixture : Il2CppObjectBase
{
    public GeneratedFixture(IntPtr pointer) : base(pointer) { }
    public static IntPtr NativeMethodInfoPtr_Target = (IntPtr)123;
    public static IntPtr NativeMethodInfoPtr_Public_Abstract_Virtual_New_Target = (IntPtr)123;
    public static IntPtr NativeMethodInfoPtr_ZeroTarget;
    public static string WrongType = "wrong";
    public IntPtr InstancePointer;
    public void Target() { }
    public void ZeroTarget() => GC.KeepAlive(NativeMethodInfoPtr_ZeroTarget);
    public void NativeAbstractTarget() => GC.KeepAlive(NativeMethodInfoPtr_Public_Abstract_Virtual_New_Target);
    public void Unresolved() { }
    public void Generic<T>() { }
}
public class DerivedGenerated : GeneratedFixture { public DerivedGenerated(IntPtr pointer) : base(pointer) { } }
public abstract class AbstractGenerated : Il2CppObjectBase
{
    protected AbstractGenerated(IntPtr pointer) : base(pointer) { }
    public abstract void Target();
}
public static class ThrowingFields
{
    public static IntPtr Pointer;
    static ThrowingFields() => throw new InvalidOperationException("test initializer failure");
}
