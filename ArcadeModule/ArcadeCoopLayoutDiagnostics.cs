namespace ArcadeModule;
public static class ArcadeCoopLayoutDiagnostics
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
}
