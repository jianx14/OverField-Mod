namespace ArcadeModule;
/// <summary>Unique entry point for this release; avoids older unloaded assemblies in the host reflection caller.</summary>
public static class ArcadeLiveDiagnostics105
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
 public static void Beacon(string action, string path) => NativeArcadeBeacon.Verify(action, path);
}
