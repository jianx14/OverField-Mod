namespace ArcadeModule;
public static class ArcadeAcceptance111
{
 public static void UI(string action, string path) => NativeArcadeUI.Verify(action, path);
 public static void Beacon(string action, string path) => NativeArcadeBeacon.Verify(action, path);
 public static void Capture(string target, string path)
 {
  MelonLoader.MelonCoroutines.Start(CaptureLater(target, path));
  if (target == "coop") NativeArcadeUI.Verify("coop", path);
  else if (target == "beacon") { NativeArcadeBeacon.Verify("host", path); NativeArcadeBeacon.Verify("pick", path); }
   else NativeArcadeBeacon.Verify(target, path);
 }
 static System.Collections.IEnumerator CaptureLater(string target, string path)
 {
  yield return new UnityEngine.WaitForSecondsRealtime(5);
  try
  {
   if (target == "coop") NativeArcadeUI.Verify("status", path);
   else NativeArcadeBeacon.Verify("status", path);
  }
  catch (System.Exception e) { System.IO.File.WriteAllText(path, e.ToString()); }
  UnityEngine.ScreenCapture.CaptureScreenshot(System.IO.Path.ChangeExtension(path, ".png"), 1);
 }
}
