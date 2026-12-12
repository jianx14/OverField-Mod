// These tests exercise placement lifecycle; native interaction is compiled against real game libs separately.
namespace MemorialPlacementModule;
internal sealed class MemorialInteraction : System.IDisposable
{
    internal MemorialInteraction(UnityEngine.GameObject root, System.Action callback, System.Action<string> report) { }
    internal string Status => "stub";
    internal void Update() { }
    public void Dispose() { }
}
internal static class MemorialAction
{
    internal static int Resolve(System.Action<string> report) => 1;
    internal static void Play(int id, System.Action<string> report) { }
}
