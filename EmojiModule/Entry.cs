using System.Reflection;
using ModLoader;

namespace EmojiModule;
public sealed class Entry : ILogic
{
    public string Name => "EmojiModule";
    public string Version => typeof(Entry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";
    private EmojiRuntime? _runtime;
    public void OnLoad()
    {
        if (typeof(Chat.Client.ChatClient).GetEvent("EmojiReceived") == null ||
            typeof(Chat.Client.ChatClient).GetMethod("SendEmojiAsync", new[] { typeof(string), typeof(string), typeof(string), typeof(CancellationToken) }) == null)
            throw new InvalidOperationException("自定义表情需要更新 mod.dll、Logic.dll 和频道服务器，更新宿主后重启游戏。");
        try { Start(); } catch { OnUnload(); throw; }
    }
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private void Start() { _runtime = new EmojiRuntime(); _runtime.Start(); }
    public void OnUpdate() => _runtime?.Update();
    public void OnUnload() { try { _runtime?.Dispose(); } finally { _runtime = null; } }
}
