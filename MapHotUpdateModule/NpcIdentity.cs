using System;
using System.Collections.Generic;
using System.Linq;

namespace MapHotUpdateModule;

// Pure name matching: recognize only configured prefabs and observed instance suffixes.
internal static class NpcIdentity
{
    public static string Clean(string name) => name.Replace("(Clone)", "", StringComparison.Ordinal).Trim();

    public static string? InstanceId(string name)
    {
        var clean = Clean(name);
        var split = clean.LastIndexOf('_');
        if (split < 0 || split == clean.Length - 1) return null;
        var suffix = clean.Substring(split + 1);
        return suffix.All(c => c >= '0' && c <= '9') ? suffix : null;
    }

    public static string? FindAnchor(string instanceName, string prefab,
        IReadOnlyDictionary<string, string> byId, IReadOnlyDictionary<string, string> byPrefab)
    {
        if (byId.TryGetValue(Clean(instanceName), out var exact)) return exact;
        var id = InstanceId(instanceName);
        if (id != null && byId.TryGetValue(id, out var anchor)) return anchor;
        return byPrefab.TryGetValue(prefab, out var fallback) ? fallback : null;
    }

    public static string Normalize(string name, IEnumerable<string> configuredPrefabs)
    {
        var clean = Clean(name);
        var known = new HashSet<string>(configuredPrefabs, StringComparer.Ordinal);
        // Preserve numeric prefab variants such as Fashion_1002 when explicitly configured.
        if (known.Contains(clean)) return clean;
        var candidate = InstanceId(clean) != null ? clean.Substring(0, clean.LastIndexOf('_')) : clean;
        if (known.Contains(candidate)) return candidate;
        const string footrest = "_带垫脚";
        if (candidate.EndsWith(footrest, StringComparison.Ordinal))
        {
            var baseName = candidate.Substring(0, candidate.Length - footrest.Length);
            if (known.Contains(baseName)) return baseName;
        }
        // Never infer a person just because an unknown object has a similar prefix.
        return clean;
    }
}
