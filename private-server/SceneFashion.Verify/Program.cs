using System.Reflection;
using Mono.Cecil;
using OverField.PrivateServer;

int checks = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception(label); checks++; Console.WriteLine("PASS " + label); }
var repair = SceneFashionCompatibility.CreateRepair(typeof(Character));
Check(!repair(null), "absent character untouched");
var noOutfit = new Character();
Check(!repair(noOutfit) && noOutfit.OutfitPreset == null, "absent outfit remains absent");
var value = new Character { CharId = 37, OutfitPreset = new Preset { HairId = 12345 } };
try { new Model().UpdateOtherFashion(value); throw new Exception("must reproduce consumer NRE"); } catch (NullReferenceException) { checks++; }
Check(repair(value), "missing nested message repaired");
Check(value.OutfitPreset.HideInfo is { HideOrn: false, HideBraid: false }, "protobuf bool defaults are both false");
new Model().UpdateOtherFashion(value);
Check(value.CharId == 37 && value.OutfitPreset.HairId == 12345, "identity and outfit ID preserved");
var existing = value.OutfitPreset.HideInfo;
existing!.HideOrn = existing.HideBraid = true;
Check(!repair(value) && ReferenceEquals(existing, value.OutfitPreset.HideInfo) && existing.HideOrn && existing.HideBraid, "explicit hide preferences and existing message preserved");
Check(!repair(value), "repeated consumption is idempotent");
var harmony = new HarmonyLib.Harmony();
SceneFashionCompatibility.Install(harmony, n => n.EndsWith("CharacterModel") ? typeof(Model) : typeof(Character));
Check(harmony.Target?.Name == "UpdateOtherFashion" && harmony.Prefix != null, "only other-player consumer patched");
value.OutfitPreset.HideInfo = null;
harmony.Prefix!.Invoke(null, new object?[] { value });
new Model().UpdateOtherFashion(value);
Check(value.OutfitPreset.HideInfo != null && MelonLoader.MelonLogger.Messages.Any(m => m.Contains("supplied absent HideInfo")), "installed production prefix repairs before original consumer and reports no identity");
Check(MelonLoader.MelonLogger.Messages.All(m => !m.Contains("12345")), "logs exclude outfit and character IDs");
var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
using var native = AssemblyDefinition.ReadAssembly(Path.Combine(root, "libs/Assembly-CSharp.dll"));
var character = native.MainModule.Types.Single(t => t.FullName == "Il2CppPb.SceneCharacter");
var outfit = native.MainModule.Types.Single(t => t.FullName == "Il2CppPb.SceneCharacterOutfitPreset");
var hide = native.MainModule.Types.Single(t => t.FullName == "Il2CppPb.OutfitHideInfo");
Check(character.Properties.Single(p => p.Name == "OutfitPreset").PropertyType.FullName == outfit.FullName, "shipped interop SceneCharacter.OutfitPreset contract");
var prop = outfit.Properties.Single(p => p.Name == "HideInfo");
Check(prop.PropertyType.FullName == hide.FullName && prop.GetMethod.IsPublic && prop.SetMethod.IsPublic, "shipped HideInfo getter/setter contract");
Check(hide.Methods.Any(m => m.IsConstructor && m.IsPublic && !m.IsStatic && m.Parameters.Count == 0), "shipped nested message has public empty constructor");
Check(new[] { "HideOrn", "HideBraid" }.All(n => hide.Properties.Single(p => p.Name == n).PropertyType.FullName == "System.Boolean"), "shipped HideInfo has boolean flags");
var consumer = native.MainModule.Types.Single(t => t.FullName == "Il2CppInutan.CharacterModel").Methods.Single(m => m.Name == "UpdateOtherFashion");
Check(consumer.IsPublic && !consumer.IsStatic && consumer.ReturnType.FullName == "System.Void" && consumer.Parameters.Count == 1 && consumer.Parameters[0].ParameterType.FullName == character.FullName, "exact shipped consumer signature");
using var product = AssemblyDefinition.ReadAssembly(Path.Combine(root, "private-server/client/OverField.PrivateServer.dll"));
var production = product.MainModule.Types.Single(t => t.Name == "SceneFashionCompatibility");
Check(production.Methods.Where(m => m.HasBody).SelectMany(m => m.Body.Instructions).All(i => i.Operand is not MethodReference r || r.Name != "get_Instance"), "actual production compatibility never invokes system singleton getters");
Check(product.CustomAttributes.Single(a => a.AttributeType.Name == "MelonInfoAttribute").ConstructorArguments[2].Value?.ToString() == "0.9.13", "actual production version 0.9.13");
Console.WriteLine($"PASS {checks} fashion compatibility checks; runtime detour/IFix behavior still requires game retest");

public sealed class Character { public int CharId { get; set; } public Preset? OutfitPreset { get; set; } }
public sealed class Preset { public int HairId { get; set; } public Hide? HideInfo { get; set; } }
public sealed class Hide { public bool HideOrn { get; set; } public bool HideBraid { get; set; } }
public sealed class Model { public void UpdateOtherFashion(Character value) { _ = value.OutfitPreset!.HideInfo!.HideOrn; } }
namespace HarmonyLib {
 public sealed class HarmonyMethod { public MethodInfo Method; public HarmonyMethod(MethodInfo method) { Method = method; } }
 public sealed class Harmony { public MethodInfo? Target, Prefix; public void Patch(MethodInfo target, HarmonyMethod prefix) { Target = target; Prefix = prefix.Method; } }
}
namespace MelonLoader { public static class MelonLogger { public static readonly List<string> Messages = new(); public static void Msg(string text) => Messages.Add(text); public static void Warning(string text) => Messages.Add(text); } }
