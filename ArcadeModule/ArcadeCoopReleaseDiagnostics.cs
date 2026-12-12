namespace ArcadeModule;
public static class ArcadeCoopReleaseDiagnostics
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
}
