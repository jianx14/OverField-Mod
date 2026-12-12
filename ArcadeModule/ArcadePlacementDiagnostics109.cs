namespace ArcadeModule;
public static class ArcadePlacementDiagnostics109
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
 public static void Beacon(string action, string path) => NativeArcadeBeacon.Verify(action, path);
}
