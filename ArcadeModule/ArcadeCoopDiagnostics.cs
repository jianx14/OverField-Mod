namespace ArcadeModule;
public static class ArcadeCoopDiagnostics
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
}
