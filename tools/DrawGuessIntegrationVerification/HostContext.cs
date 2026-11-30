using System.Reflection;
using mod.st;

internal static class HostContext
{
    private static readonly PropertyInfo Instance = typeof(NetChater).GetProperty("Instance")!;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NetChater, Logic.Network.BusinessNetworkRuntime> Backends = new();
    public static void Select(NetChater host)
    {
        Instance.SetValue(null, host);
        Backends.GetValue(host, h => { var runtime = new Logic.Network.BusinessNetworkRuntime(h); h.AttachRuntime(runtime); return runtime; });
    }
}

namespace UnityEngine
{
    public sealed class Transform { public void SetParent(Transform parent) { } }
    public sealed class GameObject
    {
        public GameObject(string name) { }
        public Transform transform = new();
    }
}
namespace mod.st
{
    public sealed class NetPlayer
    {
        public static UnityEngine.GameObject root = new("TestPlayers");
        public static NetPlayer Instance = new();
        public Dictionary<string, UnityEngine.GameObject> players = new();
        public Dictionary<string, List<string>> FollowplayersList = new();
        public void reset() { players.Clear(); FollowplayersList.Clear(); }
    }
}
