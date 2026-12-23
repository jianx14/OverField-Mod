using System.Reflection;
using Il2CppInutan;
using LocalHomeModule;
using mod;
using mod.st;

const long uid=10101, guest=20202;
const string ownRoom="10101", guestRoom="20202";
var game=IHomeSystem.sys;
var player=PlayerSystem.Instance;
var net=NetChater.Instance;
var name="ChannelTest-"+Guid.NewGuid().ToString("N");
TipMsgCore.i.mainplayername=name;
player.PlayerEntities.Add(uid,new(new(name)));
using var runtime=new HomeRuntime();

void Check(bool condition,string reason)
{
    if(!condition) throw new InvalidOperationException(reason);
    Console.WriteLine("PASS "+reason);
}
void Reject(Action action,string reason)
{
    try { action(); }
    catch(InvalidOperationException e) when(e.Message.Contains("角色 UID")) { Check(true,reason); return; }
    throw new InvalidOperationException(reason);
}
void Command(params string[] a) => runtime.Command(new[]{"lh"}.Concat(a).ToArray());
FieldInfo Field(string name) => typeof(HomeRuntime).GetField(name,BindingFlags.Instance|BindingFlags.NonPublic)!;
Task Pending() => (Task)Field("sending").GetValue(runtime)!;
void SendDue()
{
    runtime.Tick();
    Field("publishAt").SetValue(runtime,DateTime.MinValue);
    Field("quietUntil").SetValue(runtime,DateTime.MinValue);
    runtime.Tick();
}
void Join(string room)
{
    net.DesiredChannel=room;
    net.ChannelRevision++;
    net.ChannelReady=true;
}
bool IsRequest(string text) => LayoutCodec.Decode(text)?.Kind=="request";

game.channelId=uid;
Join(ownRoom);
Command("on");
Reject(()=>Command("add","12"),"unknown UID cannot place in a matching-looking channel");
player.MainPlayerID=uid;
Check(!runtime.CanEdit,"UI waits until the current character UID is available to the runtime");
runtime.Tick();
Check(runtime.CanEdit,"matching UID enables editing");
net.ChannelReady=false;
Command("add","12");
runtime.Tick();
Check(runtime.Items.Length==1 && game.Created.Single().Item==12,"own home can place while chat is disconnected");

net.Client.Sent.Clear();
net.ChannelGate.Wait();
Join(ownRoom);
SendDue();
Task oldBatch=Pending();
Check(!oldBatch.IsCompleted,"owner publish waits for the shared channel lock");
game.channelId=guest;
Check(!runtime.CanEdit,"native room change locks the UI before the chat room update");
Reject(()=>Command("move","1","0","0","0","90"),"command rejects edits before chat updates to the visitor room");
Reject(()=>runtime.GeneratePattern("line",12,1,1,1),"visitor cannot place through the graph editor");
Reject(()=>runtime.Undo(),"visitor cannot mutate the layout through undo");
Reject(()=>runtime.SetMechanismDebug(true),"visitor cannot start an independent mechanism preview");
Check(game.Created[0].Destroyed && runtime.Items.Length==1,"leaving cleans up furniture and retains the saved layout");
net.ChannelGate.Release();
await oldBatch.WaitAsync(TimeSpan.FromSeconds(3));
Check(net.Client.Sent.IsEmpty,"queued owner payload is canceled even before the chat room changes");

Join(guestRoom);
SendDue();
await Pending();
Check(net.Client.Sent.Count==2 && net.Client.Sent.All(p=>p.Channel==guestRoom && (p.Text=="LHP1:on" || IsRequest(p.Text))),"visitor subscribes and sends only a request");
foreach(var frame in LayoutCodec.Encode(new[]{new Placement(1,32,0,0,0,0)})) net.Receive(guestRoom,"host",frame);
SendDue();
Check(game.Created.Any(p=>p.Item==32 && !p.Destroyed),"visitor sees the current room's furniture");
net.Receive(guestRoom,"host","LHMH1:123:123");
SendDue();
await Pending();
Check(net.Client.Sent.Count(p=>IsRequest(p.Text))==2,"visitor requests recovery after missing a mechanism baseline");
net.Client.Sent.Clear();
net.Receive(guestRoom,"host",LayoutCodec.EncodeRequest());
SendDue();
Check(net.Client.Sent.IsEmpty,"visitor does not answer other players' snapshot requests");
Command("off");
await Pending();
Check(net.Client.Sent.SequenceEqual(new[]{(guestRoom,"LHP1:off")}),"visitor off only unsubscribes");

game.channelId=uid;
Join(ownRoom);
net.Client.Sent.Clear();
Command("on");
SendDue();
await Pending();
Check(runtime.CanEdit && runtime.Items.Length==1 && game.Created.Last() is {Item:12,Destroyed:false},"returning to the UID channel restores the saved furniture and editing");
Check(net.Client.Sent.Any(p=>p.Channel==ownRoom && LayoutCodec.Decode(p.Text) is { Kind: "begin", Count: 1 }),"returning republishes an owner snapshot");
Command("off");
await Pending();
