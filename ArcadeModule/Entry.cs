using System.Reflection;
using ModLoader;
namespace ArcadeModule;
public sealed class Entry : ILogic, IServiceProvider
{
 public string Name => "ArcadeModule";
 public string Version => "1.0.32";
 private ArcadeRuntime? _runtime;
 public void OnLoad() { if (_runtime != null) return; try { _runtime = new ArcadeRuntime(); _runtime.Start(); } catch { OnUnload(); throw; } }
 public void OnUpdate() => _runtime?.Update();
 public void OnUnload() { try { _runtime?.Dispose(); } finally { _runtime = null; ArcadeBeaconProbe.Clear(); } }
 public object? GetService(Type type) => type == typeof(IReadOnlyDictionary<string,Action>) ? new System.Collections.ObjectModel.ReadOnlyDictionary<string,Action>(new Dictionary<string,Action> { ["open"] = () => _runtime?.Open(), ["close"] = () => _runtime?.Close() }) : null;
}
