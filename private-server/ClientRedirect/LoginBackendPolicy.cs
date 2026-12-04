namespace OverField.PrivateServer;

/// <summary>Choose who owns authentication and routing before installing any game hooks.</summary>
public static class LoginBackendPolicy
{
    // player_patch.py passes both values to native_launch.py, which inherits them
    // into the game even when private-channel login is disabled. This only chooses
    // ownership; it does not authenticate the launcher or trust its remote server.
    // Never read/log the launcher's account ticket, or infer ownership from a
    // running process, a leftover file, or the presence of launcher-installed DLLs.
    public static bool HasLauncherStartupMarkers(Func<string, string?> getEnvironment)
    {
        string? port = getEnvironment("OF_LOCAL_GAME_PORT");
        string? realm = getEnvironment("OF_SF_REALM_URL");
        return port != null && port.Length is >= 1 and <= 5 && port.All(c => c is >= '0' and <= '9') &&
            int.TryParse(port, out int number) && number is >= 1 and <= 65535 &&
            realm != null && realm.Length <= 2048 && !realm.Any(char.IsWhiteSpace) &&
            Uri.TryCreate(realm, UriKind.Absolute, out var uri) && uri.Scheme == "https" &&
            uri.Host.Length > 0 && uri.Port is >= 1 and <= 65535 && uri.AbsolutePath == "/" &&
            uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0;
    }

    public static bool IsDirect(string backend) => string.Equals(backend, "OFSFDirect", StringComparison.OrdinalIgnoreCase);

    public static bool UseExternalLauncher(string backend)
    {
        if (string.Equals(backend, "OFSFLauncher", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(backend, "Lolo", StringComparison.OrdinalIgnoreCase) || IsDirect(backend)) return false;
        throw new ArgumentException("Unknown LoginBackend. Use Lolo, OFSFDirect or OFSFLauncher.", nameof(backend));
    }
}
