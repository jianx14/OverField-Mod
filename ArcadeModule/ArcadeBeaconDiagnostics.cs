namespace ArcadeModule;
/// <summary>Versioned reflection entry avoids resolving a previously unloaded diagnostics assembly.</summary>
public static class ArcadeBeaconDiagnostics205
{
    public static void Verify(string action, string path) => NativeArcadeBeacon.Verify(action, path);
}
