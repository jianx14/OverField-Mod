namespace ArcadeModule;
public static class ArcadeCoopFinalDiagnostics
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
}
