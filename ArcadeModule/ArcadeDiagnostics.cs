namespace ArcadeModule;
/// <summary>Main-thread diagnostics callable through the local command API.</summary>
public static class ArcadeDiagnostics
{
    public static void Beacon(string action, string path) => NativeArcadeBeacon.Verify(action, path);
    public static void Verify(string action, string path) => NativeArcadeUI.Verify(action, path);
    public static void Update() => _ = ModLoader.LogicUpdater.Instance.CheckSingleModuleAsync("arcade");
    public static void UpdateNetwork() => _ = ModLoader.LogicUpdater.Instance.CheckSingleModuleAsync("logic_main");
}
