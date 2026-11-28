using System;
using System.IO;
using System.Security;
using System.Threading;

namespace BilibiliScreenModule;

/// <summary>Embedded hosts may have no AppContext.BaseDirectory. Never resolve an empty path against cwd.</summary>
internal static class BilibiliPaths
{
    private static string? root = ResolveRoot(
        () => AppContext.BaseDirectory,
        () => Path.GetDirectoryName(Environment.ProcessPath));

    internal static string? Root => Volatile.Read(ref root);
    internal static string? DataDirectory => Root is string value ? Path.Combine(value, "UserData", "BilibiliScreen") : null;

    internal static void Configure(params Func<string?>[] candidates) => Volatile.Write(ref root, ResolveRoot(candidates));

    internal static string? ResolveRoot(params Func<string?>[] candidates)
    {
        foreach (var candidate in candidates)
        {
            try
            {
                string? path = candidate();
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) continue;
                string fullPath = Path.GetFullPath(path);
                if (Directory.Exists(fullPath)) return fullPath;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is IOException
                || ex is SecurityException || ex is UnauthorizedAccessException || ex is InvalidOperationException
                || ex is TypeInitializationException || ex is MissingMemberException)
            { /* Try the next host-provided candidate; optional media storage must not block module loading. */ }
        }
        return null;
    }
}
