using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Chat.Client;

namespace mod.Network;

/// <summary>Implemented by the collectible Logic module. No transport or protocol implementation belongs here.</summary>
public interface IBusinessNetworkBackend : IDisposable
{
    long ConnectionEpoch { get; }
    bool IsConnected { get; }
    bool IsConnecting { get; }
    bool ChannelReady { get; }
    string? Nick { get; }
    string SessionId { get; }
    string ServerJson { get; }
    bool LastListTruncated { get; }
    IReadOnlyList<string> Channels { get; }
    string DesiredChannel { get; }
    int ChannelRevision { get; }
    event Action<ChatMessage>? MessageReceived;
    event Action<ChannelEventInfo>? ChannelEvent;
    event Action<bool, string>? ConnectionChanged;
    event Action? ChannelBecameReady;
    event Action<long, string, string>? Notification;
    event Action<long, string>? ConnectionClosed;
    Task ConnectAsync(string host, int port, string nick, CancellationToken cancellationToken);
    void Disconnect();
    void Tick();
    void RefreshRoster();
    void Send(string text);
    Task<string> RequestAsync(long connectionEpoch, string command, string fieldsJson, CancellationToken cancellationToken);
}

/// <summary>Stable error across collectible assembly boundaries.</summary>
public sealed class BusinessNetworkException : Exception
{
    public string Code { get; }
    public BusinessNetworkException(string code, string message) : base(message) { Code = code; }
}
