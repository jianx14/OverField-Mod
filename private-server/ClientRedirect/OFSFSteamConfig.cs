using System.Reflection;

namespace OverField.PrivateServer;

/// <summary>Steam's original Unity data stays intact; configure the private HostPlayMode in memory.</summary>
internal static class OFSFSteamConfig
{
    private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
    private const string SteamBuild = "2026-10-24-12-00-58";
    private sealed record Change(object Target, MemberInfo Member, object? Before, object After);

    // Call on the game thread, after the loopback dispatch has started. No launcher environment is used.
    internal static void Install(string origin, string build)
    {
        if (build != SteamBuild || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
            uri.Scheme != "http" || !uri.IsLoopback || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidOperationException("Invalid Steam private startup target.");
        string address = uri.GetLeftPart(UriPartial.Authority);
        var changes = new List<Change>();
        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("Il2Cpp.InitConfigAsset", false))
                .FirstOrDefault(t => t != null) ?? throw new InvalidOperationException();
            object? asset = null;
            var get = type.GetMethod("GetAssetInstance", Flags, null, Type.EmptyTypes, null);
            if (get?.IsStatic == true)
            {
                try { asset = get.Invoke(null, null); }
                catch (Exception) { /* Some builds initialize through _Instance instead. */ }
            }
            if (asset == null)
            {
                var instance = Find(type, "_Instance");
                if (instance != null && IsStatic(instance)) asset = Read(instance, null);
            }
            if (asset == null || !type.IsInstanceOfType(asset)) throw new InvalidOperationException();

            // Collect and validate the complete contract before changing either config.
            foreach (string container in new[] { "field_Public_ConfigProperty_0", "Release" })
            {
                var member = Find(type, container) ?? throw new InvalidOperationException();
                if (IsStatic(member)) throw new InvalidOperationException();
                var config = Read(member, asset) ?? throw new InvalidOperationException();
                Add(changes, config, "YooAssetMode", 2);
                Add(changes, config, "LoginServer", address);
                Add(changes, config, "CDNAddress", address + "/Resources");
                Add(changes, config, "FallBackCDNAddress", address + "/Resources");
                Add(changes, config, "ProgramVersion", build);
                Add(changes, config, "IsVerifyProgramVersion", false);
            }
        }
        catch (Exception)
        {
            throw new InvalidOperationException("Steam startup config contract is unavailable or changed.");
        }

        try
        {
            foreach (var change in changes) Write(change.Member, change.Target, change.After);
            foreach (var change in changes)
                if (!Equals(Read(change.Member, change.Target), change.After)) throw new InvalidOperationException();
        }
        catch (Exception)
        {
            // Best-effort restoration also covers setters that mutate before throwing.
            foreach (var change in changes.AsEnumerable().Reverse())
                try { Write(change.Member, change.Target, change.Before); } catch (Exception) { }
            // Do not include reflection/SDK exception text or caller values in diagnostics.
            throw new InvalidOperationException("Steam startup config could not be applied and verified.");
        }
    }

    private static void Add(List<Change> changes, object target, string name, object value)
    {
        var member = Find(target.GetType(), name) ?? throw new InvalidOperationException();
        Type type;
        switch (member)
        {
            case PropertyInfo p when p.GetIndexParameters().Length == 0 && p.GetMethod != null && p.SetMethod != null && !p.GetMethod.IsStatic && !p.SetMethod.IsStatic:
                type = p.PropertyType;
                break;
            case FieldInfo f when !f.IsStatic && !f.IsInitOnly && !f.IsLiteral:
                type = f.FieldType;
                break;
            default: throw new InvalidOperationException();
        }
        if (name == "YooAssetMode" && type.IsEnum)
        {
            if (!Enum.IsDefined(type, "HostPlayMode") || Convert.ToInt64(Enum.Parse(type, "HostPlayMode")) != 2)
                throw new InvalidOperationException();
            value = Enum.ToObject(type, 2);
        }
        else if (type != value.GetType()) throw new InvalidOperationException();
        changes.Add(new Change(target, member, Read(member, target), value));
    }

    private static MemberInfo? Find(Type type, string name) => (MemberInfo?)type.GetProperty(name, Flags) ?? type.GetField(name, Flags);
    private static bool IsStatic(MemberInfo member) => member is FieldInfo f ? f.IsStatic : ((PropertyInfo)member).GetMethod?.IsStatic == true;
    private static object? Read(MemberInfo member, object? target) => member is PropertyInfo p ? p.GetValue(target) : ((FieldInfo)member).GetValue(target);
    private static void Write(MemberInfo member, object target, object? value)
    {
        if (member is PropertyInfo p) p.SetValue(target, value);
        else ((FieldInfo)member).SetValue(target, value);
    }
}
