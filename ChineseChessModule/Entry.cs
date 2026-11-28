using System.Collections.Generic;
using System;
using System.Reflection;
using ModLoader;
using MelonLoader;

namespace ChineseChessModule;
public sealed class Entry : ILogic, IServiceProvider
{
    public string Name => "ChineseChessModule";
    public string Version => typeof(Entry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "1.0.0";
    private ChessRuntime? _runtime;
    private ChessPresentation? _display;
    public object? GetService(Type serviceType) => serviceType == typeof(IReadOnlyDictionary<string, Action>)
        ? new System.Collections.ObjectModel.ReadOnlyDictionary<string, Action>(new Dictionary<string, Action>
        {
            ["open"] = () => _display?.Show(true),
            ["close"] = () => _display?.Show(false),
        }) : null;
    public void OnLoad()
    {
        if (_runtime != null) return;
        try { _runtime = new ChessRuntime(); _runtime.Start(); _display = new ChessPresentation(_runtime); MelonLogger.Msg("[ChineseChess] 已加载，通过模组动作或 xq 打开中国象棋"); }
        catch { OnUnload(); throw; }
    }
    public void OnUpdate() { _runtime?.Update(); _display?.Update(); }
    public void OnUnload() { try { _display?.Dispose(); } finally { _display = null; _runtime?.Dispose(); _runtime = null; } }
}
