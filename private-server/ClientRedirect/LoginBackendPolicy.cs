namespace OverField.PrivateServer;

/// <summary>Choose who owns authentication and routing before installing any game hooks.</summary>
public static class LoginBackendPolicy
{
    public static bool IsDirect(string backend) => string.Equals(backend, "OFSFDirect", StringComparison.OrdinalIgnoreCase);

    public static bool UseExternalLauncher(string backend)
    {
        if (string.Equals(backend, "OFSFLauncher", StringComparison.OrdinalIgnoreCase)) return true;
        if (string.Equals(backend, "Lolo", StringComparison.OrdinalIgnoreCase) || IsDirect(backend)) return false;
        throw new ArgumentException("Unknown LoginBackend. Use Lolo, OFSFDirect or OFSFLauncher.", nameof(backend));
    }
}
