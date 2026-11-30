using System.Reflection;
using System.Reflection.Emit;
using OverField.PrivateServer;

const string Origin = "http://127.0.0.1:19371";
const string Build = "2026-10-24-12-00-58";
bool fields = args.Contains("fields");
Type assetType = SyntheticAsset(fields);
int checks = 0;
void Check(bool ok, string message) { if (!ok) throw new Exception(message); checks++; }
void Set(MemberInfo m, object? target, object? value) { if (m is PropertyInfo p) p.SetValue(target, value); else ((FieldInfo)m).SetValue(target, value); }
object? Get(MemberInfo m, object? target) => m is PropertyInfo p ? p.GetValue(target) : ((FieldInfo)m).GetValue(target);
MemberInfo Member(Type t, string n) => (MemberInfo?)t.GetProperty(n) ?? t.GetField(n) ?? throw new Exception("Fixture member missing");
void Fixture(object? first, object? release)
{
    object asset = Activator.CreateInstance(assetType)!;
    Set(Member(assetType, "field_Public_ConfigProperty_0"), asset, first);
    Set(Member(assetType, "Release"), asset, release);
    Set(Member(assetType, "_Instance"), null, asset);
}
void Verify(object config)
{
    object? Value(string name) => Get(Member(config.GetType(), name), config);
    Check(Convert.ToInt32(Value("YooAssetMode")) == 2, "HostPlayMode must be numeric 2");
    Check(Equals(Value("LoginServer"), Origin), "Wrong login origin");
    Check(Equals(Value("CDNAddress"), Origin + "/Resources"), "Wrong CDN");
    Check(Equals(Value("FallBackCDNAddress"), Origin + "/Resources"), "Wrong fallback CDN");
    Check(Equals(Value("ProgramVersion"), Build), "Wrong build");
    Check(Equals(Value("IsVerifyProgramVersion"), false), "Version verification remains enabled");
}
void Reject(string message, Action action)
{
    try { action(); }
    catch (InvalidOperationException ex)
    {
        Check(ex.InnerException == null && !ex.Message.Contains("SECRET"), "Raw diagnostic leaked");
        checks++; return;
    }
    throw new Exception(message);
}

// The actual helper consumes explicit arguments even in a contaminated launcher environment.
Environment.SetEnvironmentVariable("OF_SF_LOGIN", "SECRET-invalid");
Environment.SetEnvironmentVariable("OF_SF_CDN", "SECRET-invalid");
Environment.SetEnvironmentVariable("OF_SF_YOO_MODE", "1");
var properties = new PropertiesConfig();
var fieldConfig = new FieldsConfig();
Fixture(properties, fieldConfig);
OFSFSteamConfig.Install(Origin + "/", Build);
Verify(properties); Verify(fieldConfig);
OFSFSteamConfig.Install(Origin, Build); // repeated application is harmless
Verify(properties); Verify(fieldConfig);
var enumFields = new EnumFieldsConfig();
Fixture(new PropertiesConfig(), enumFields);
OFSFSteamConfig.Install(Origin, Build);
Verify(enumFields);

foreach (object? invalid in new object?[] { null, new MissingConfig(), new ChangedConfig(), new ReadOnlyConfig(), new WrongEnumConfig() })
{
    var untouched = new PropertiesConfig();
    Fixture(untouched, invalid);
    Reject("Changed contract accepted", () => OFSFSteamConfig.Install(Origin, Build));
    Check(untouched.LoginServer == "original" && untouched.YooAssetMode == Mode.OfflinePlayMode && untouched.IsVerifyProgramVersion,
        "First config mutated before full validation");
}

// A valid-looking setter can fail readback; restore previously written config values.
var original = new PropertiesConfig();
Fixture(original, new IgnoresWritesConfig());
Reject("Ignored writes accepted", () => OFSFSteamConfig.Install(Origin, Build));
Check(original.LoginServer == "original" && original.YooAssetMode == Mode.OfflinePlayMode && original.CDNAddress == "original" && original.IsVerifyProgramVersion,
    "Readback failure did not roll back earlier writes");

Fixture(original, new ThrowingConfig());
Reject("Throwing setter accepted", () => OFSFSteamConfig.Install(Origin, Build));
Check(original.LoginServer == "original" && original.YooAssetMode == Mode.OfflinePlayMode, "Setter failure did not roll back");

Set(Member(assetType, "_Instance"), null, null);
Reject("Missing instance accepted", () => OFSFSteamConfig.Install(Origin, Build));
foreach (string bad in new[] { "https://127.0.0.1:19371", "http://example.com", "http://127.0.0.1/path", "http://user@127.0.0.1", "http://127.0.0.1/?x=1", "http://127.0.0.1/#x" })
    Reject("Invalid target accepted", () => OFSFSteamConfig.Install(bad, Build));
Reject("Wrong build accepted", () => OFSFSteamConfig.Install(Origin, "2026-10-21-14-05-50"));
Console.WriteLine($"Steam config synthetic {(fields ? "field/fallback" : "property/factory")} verification passed: {checks} checks; real Steam runtime unverified.");

static Type SyntheticAsset(bool fields)
{
    var module = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("SteamSynthetic"), AssemblyBuilderAccess.Run).DefineDynamicModule("Main");
    var type = module.DefineType("Il2Cpp.InitConfigAsset", TypeAttributes.Public | TypeAttributes.Class);
    type.DefineDefaultConstructor(MethodAttributes.Public);
    FieldBuilder Add(string name, Type valueType, bool isStatic)
    {
        var field = type.DefineField(fields ? name : "backing_" + name, valueType,
            (fields ? FieldAttributes.Public : FieldAttributes.Private) | (isStatic ? FieldAttributes.Static : 0));
        if (fields) return field;
        var property = type.DefineProperty(name, PropertyAttributes.None, valueType, null);
        var flags = MethodAttributes.Public | MethodAttributes.SpecialName | MethodAttributes.HideBySig | (isStatic ? MethodAttributes.Static : 0);
        var get = type.DefineMethod("get_" + name, flags, valueType, Type.EmptyTypes);
        var il = get.GetILGenerator();
        if (!isStatic) il.Emit(OpCodes.Ldarg_0);
        il.Emit(isStatic ? OpCodes.Ldsfld : OpCodes.Ldfld, field); il.Emit(OpCodes.Ret);
        var set = type.DefineMethod("set_" + name, flags, null, new[] { valueType });
        il = set.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        if (!isStatic) il.Emit(OpCodes.Ldarg_1);
        il.Emit(isStatic ? OpCodes.Stsfld : OpCodes.Stfld, field); il.Emit(OpCodes.Ret);
        property.SetGetMethod(get); property.SetSetMethod(set);
        return field;
    }
    var instance = Add("_Instance", type, true);
    Add("field_Public_ConfigProperty_0", typeof(object), false);
    Add("Release", typeof(object), false);
    if (!fields)
    {
        var method = type.DefineMethod("GetAssetInstance", MethodAttributes.Public | MethodAttributes.Static, type, Type.EmptyTypes);
        var il = method.GetILGenerator(); il.Emit(OpCodes.Ldsfld, instance); il.Emit(OpCodes.Ret);
    }
    return type.CreateType()!;
}

public enum Mode { OfflinePlayMode = 1, HostPlayMode = 2 }
public enum WrongMode { OfflinePlayMode = 1, HostPlayMode = 3 }
public class PropertiesConfig
{
    public Mode YooAssetMode { get; set; } = Mode.OfflinePlayMode;
    public virtual string LoginServer { get; set; } = "original";
    public string CDNAddress { get; set; } = "original";
    public string FallBackCDNAddress { get; set; } = "original";
    public string ProgramVersion { get; set; } = "original";
    public bool IsVerifyProgramVersion { get; set; } = true;
}
public sealed class FieldsConfig
{
    public int YooAssetMode = 1;
    public string LoginServer = "original", CDNAddress = "original", FallBackCDNAddress = "original", ProgramVersion = "original";
    public bool IsVerifyProgramVersion = true;
}
public sealed class EnumFieldsConfig
{
    public Mode YooAssetMode = Mode.OfflinePlayMode;
    public string LoginServer = "original", CDNAddress = "original", FallBackCDNAddress = "original", ProgramVersion = "original";
    public bool IsVerifyProgramVersion = true;
}
public sealed class MissingConfig
{
    public Mode YooAssetMode = Mode.OfflinePlayMode;
    public string LoginServer = "original", CDNAddress = "original", FallBackCDNAddress = "original";
    public bool IsVerifyProgramVersion = true;
}
public sealed class ChangedConfig
{
    public string YooAssetMode = "SECRET-invalid";
}
public sealed class ReadOnlyConfig
{
    public Mode YooAssetMode => Mode.OfflinePlayMode;
}
public sealed class WrongEnumConfig
{
    public WrongMode YooAssetMode = WrongMode.OfflinePlayMode;
}
public sealed class IgnoresWritesConfig : PropertiesConfig
{
    public override string LoginServer { get => "original"; set { } }
}
public sealed class ThrowingConfig : PropertiesConfig
{
    public override string LoginServer { get => "original"; set { if (value != "original") throw new Exception("SECRET raw SDK details"); } }
}
