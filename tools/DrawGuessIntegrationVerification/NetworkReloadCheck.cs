using System.Diagnostics;
using Logic.Network;
using mod.st;
using Chat.Client;

internal static class NetworkReloadCheck
{
    public static async Task<int> Run(int port)
    {
        int count=0;void Check(bool value,string label){if(!value)throw new Exception("NETWORK RELOAD FAIL: "+label);Console.WriteLine("NETWORK RELOAD PASS: "+label);count++;}
        using var host=new NetChater();using var peer=new NetChater();
        var runtime=new BusinessNetworkRuntime(host);using var peerRuntime=new BusinessNetworkRuntime(peer);
        host.AttachRuntime(runtime);peer.AttachRuntime(peerRuntime);
        async Task Until(Func<bool> test,string label){var t=Stopwatch.StartNew();while(t.Elapsed.TotalSeconds<8){host.Tick();peer.Tick();if(test())return;await Task.Delay(10);}throw new Exception("NETWORK RELOAD timeout: "+label);}
        string prefix="reload"+Guid.NewGuid().ToString("N")[..8];
        try
        {
            await host.ConnectAsync("127.0.0.1",port,prefix+"a");await peer.ConnectAsync("127.0.0.1",port,prefix+"b");
            await Until(()=>host.ChannelReady&&peer.ChannelReady,"initial channels");
            var old=host.Client!;string oldSession=old.SessionId;
            ScreenSnapshot? changed=null;peer.Client!.ScreenChanged+=s=>changed=s;
            string channel=host.DesiredChannel;
            await old.CreateScreenAsync(channel,new ScreenPlacement(1,2,3,0,2));
            var resized=await old.ResizeScreenAsync(channel,3.5);
            await Until(()=>changed?.Placement?.Width==3.5,"screen resize notification");
            Check(resized.Placement!.Width==3.5&&changed!.OwnerId==oldSession,"real TCP screen resize reaches peer with authenticated owner");
            string raw=await old.RequestJsonAsync("LIST","{}");
            Check(raw.Contains("channels"),"generic JSON request traverses production runtime and TCP transport");
            bool unknown=false;try{await old.RequestJsonAsync("FUTURE_PROTOCOL_PROBE","{\"feature\":7}");}
            catch(Chat.Protocol.ChatException e){unknown=e.Code=="unknown_command";}
            Check(unknown,"unknown module command reaches server and returns preserved protocol error without host API changes");
            host.DetachRuntime(runtime);runtime.Dispose();
            Check(host.Client==null&&!old.IsConnected,"runtime unload detaches and invalidates old facade");
            runtime=new BusinessNetworkRuntime(host);host.AttachRuntime(runtime);
            await Until(()=>host.ChannelReady,"replacement auto reconnect");
            Check(host.Client!.SessionId!=oldSession,"runtime reload restores intent using fresh authenticated TCP session");
            bool stale=false;try{await old.RequestJsonAsync("LIST","{}");}catch{stale=true;}
            Check(stale,"old facade cannot issue TCP requests on replacement session");
            host.Disconnect();host.Tick();Check(host.Client==null&&!host.IsConnected,"explicit disconnect leaves no borrowable facade");
            host.DetachRuntime(runtime);runtime.Dispose();runtime=new BusinessNetworkRuntime(host);host.AttachRuntime(runtime);
            host.Tick();await Task.Delay(100);host.Tick();Check(!host.IsConnected&&!host.IsConnecting,"runtime replacement after explicit disconnect stays offline");
        }
        finally{host.DetachRuntime(runtime);runtime.Dispose();peer.DetachRuntime(peerRuntime);}
        return count;
    }
}
