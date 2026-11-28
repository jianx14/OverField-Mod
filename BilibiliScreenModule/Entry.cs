using System.Reflection;
using MelonLoader;
using ModLoader;

namespace BilibiliScreenModule;
public sealed class Entry : ILogic, IServiceProvider
{
    public string Name => "BilibiliScreenModule";
    public string Version => typeof(Entry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";
    private ScreenRuntime? _runtime;
    public object? GetService(Type serviceType) => serviceType == typeof(IReadOnlyDictionary<string, Action>)
        ? new System.Collections.ObjectModel.ReadOnlyDictionary<string, Action>(new Dictionary<string, Action>
        {
            ["open"] = () => _runtime?.Show(),
            ["close"] = () => _runtime?.Hide(),
        }) : null;
    public void OnLoad()
    {
        if (typeof(Chat.Client.ChatClient).GetEvent("ScreenChanged") == null)
            throw new InvalidOperationException("共看屏幕需要新版 mod.dll 和频道服务器；更新宿主后重启游戏一次。");
        try { Start(); } catch { OnUnload(); throw; }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void Start() { if (_runtime != null) return; _runtime = new ScreenRuntime(); _runtime.Start(); }
    public void OnUpdate() => _runtime?.Update();
    public void OnUnload() { try { _runtime?.Dispose(); } finally { _runtime = null; } }
}
