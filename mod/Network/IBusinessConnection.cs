using System;
using System.Threading;
using System.Threading.Tasks;

namespace mod.Network;

/// <summary>Stable BCL-only business request/event boundary for module-local typed adapters.</summary>
public interface IBusinessConnection
{
    bool IsConnected { get; }
    Task<string> RequestJsonAsync(string command, string fieldsJson, CancellationToken token = default);
    event Action<string, string>? JsonNotification;
    event Action<string>? Disconnected;
}
