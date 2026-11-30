using Chat.Client;
using mod.Network;

internal sealed class FakeBackend : IBusinessNetworkBackend
{
    public long ConnectionEpoch { get; private set; }
    public bool IsConnected { get; private set; }
    public bool IsConnecting => false;
    public bool ChannelReady => IsConnected;
    public string? Nick { get; private set; }
    public string SessionId => "fake-"+ConnectionEpoch;
    public string ServerJson => "{}";
    public bool LastListTruncated => false;
    public IReadOnlyList<string> Channels => IsConnected ? new[]{"101"}:Array.Empty<string>();
    public string DesiredChannel => "101";
    public int ChannelRevision => 0;
    public event Action<ChatMessage>? MessageReceived;
    public event Action<ChannelEventInfo>? ChannelEvent;
    public event Action<bool,string>? ConnectionChanged;
    public event Action? ChannelBecameReady;
    public event Action<long,string,string>? Notification;
    public event Action<long,string>? ConnectionClosed;
    public int Connects, Disconnects, Disposals, Sends;
    public int Subscribers => Count(MessageReceived)+Count(ChannelEvent)+Count(ConnectionChanged)+Count(ChannelBecameReady)+Count(Notification)+Count(ConnectionClosed);
    static int Count(Delegate? d)=>d?.GetInvocationList().Length??0;
    public readonly List<(long Epoch,string Command,string Json)> Requests=new();
    public bool HoldRequests;
    public CancellationToken LastRequestToken;
    public Task ConnectAsync(string host,int port,string nick,CancellationToken token)
    { token.ThrowIfCancellationRequested();Connects++;ConnectionEpoch++;Nick=nick;IsConnected=true;ConnectionChanged?.Invoke(true,"connected");ChannelBecameReady?.Invoke();return Task.CompletedTask; }
    public void Disconnect(){Disconnects++;IsConnected=false;ConnectionClosed?.Invoke(ConnectionEpoch,"closed");ConnectionEpoch++;ConnectionChanged?.Invoke(false,"closed");}
    public void Tick(){}
    public void RefreshRoster(){}
    public void Send(string text){Sends++;}
    public async Task<string> RequestAsync(long connectionEpoch,string command,string fieldsJson,CancellationToken token)
    { LastRequestToken=token;Requests.Add((connectionEpoch,command,fieldsJson));if(HoldRequests)await Task.Delay(Timeout.Infinite,token);return "{\"ok\":true}"; }
    public void EmitMessage(ChatMessage message)=>MessageReceived?.Invoke(message);
    public void EmitNotification(string command,string json)=>Notification?.Invoke(ConnectionEpoch,command,json);
    public void Dispose(){Disposals++;Disconnect();}
}
