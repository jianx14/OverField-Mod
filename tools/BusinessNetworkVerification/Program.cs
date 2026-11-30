using Chat.Client;
using Chat.Protocol;
using mod.st;

int checks=0;
void Check(bool value,string label){if(!value)throw new Exception("FAIL: "+label);Console.WriteLine("PASS: "+label);checks++;}
async Task Reject(Func<Task> action,string label){bool rejected=false;try{await action();}catch(Exception e) when(e is ChatException || e is mod.Network.BusinessNetworkException || e is OperationCanceledException){rejected=true;}Check(rejected,label);}
using var host=new NetChater();
await host.ConnectAsync("127.0.0.1",12345,"tester");
var a=new FakeBackend();host.AttachRuntime(a);
Check(a.Connects==1&&host.IsConnected,"provider attach restores pending endpoint and connection intent");
var old=host.Client!;
int raw=0,closed=0;old.JsonNotification+=(_,_)=>raw++;old.Disconnected+=_=>closed++;
a.EmitNotification("FUTURE_EVENT","{}");Check(raw==1,"generic notification reaches facade without host API additions");
await old.ResizeScreenAsync("101",2.5);
Check(a.Requests.Last().Command=="SCREEN"&&a.Requests.Last().Json.Contains("resize")&&a.Requests.Last().Json.Contains("2.5"),"Bilibili resize traverses typed compatibility path");
await old.RequestJsonAsync("FUTURE_COMMAND","{\"feature\":7}");
Check(a.Requests.Last().Command=="FUTURE_COMMAND"&&a.Requests.Last().Json=="{\"feature\":7}","new module command traverses generic JSON path unchanged");
a.HoldRequests=true;using(var cancel=new CancellationTokenSource()){var pending=old.RequestJsonAsync("WAIT","{}",cancel.Token);cancel.Cancel();await Reject(()=>pending,"request cancellation reaches backend");Check(a.LastRequestToken.IsCancellationRequested,"backend receives caller cancellation token");}a.HoldRequests=false;
a.HoldRequests=true;
var unloadedPending=old.RequestJsonAsync("UNLOAD_PENDING","{}");
host.DetachRuntime(a);
await Reject(()=>unloadedPending.WaitAsync(TimeSpan.FromSeconds(2)),"detach cancels in-flight facade requests promptly");
Check(a.Subscribers==0&&a.Disposals==0&&closed==1,"detach unhooks backend events and invalidates facade without taking ownership");
a.EmitNotification("FUTURE_EVENT","{}");Check(raw==1,"detached backend cannot dispatch old facade notifications");
var b=new FakeBackend();host.AttachRuntime(b);Check(b.Connects==1&&host.IsConnected,"replacement provider restores connection intent");
host.DetachRuntime(a);Check(host.IsConnected&&b.Subscribers==6,"late old-provider detach cannot unregister replacement");
await Reject(()=>old.RequestJsonAsync("STALE","{}"),"old provider facade cannot send through replacement");Check(b.Requests.Count==0,"stale request never reaches replacement backend");
var epochOld=host.Client!;b.Disconnect();await b.ConnectAsync("127.0.0.1",12345,"tester",default);host.Tick();
Check(!ReferenceEquals(epochOld,host.Client)&&host.Client!.IsConnected,"new connection epoch creates a new facade");
await Reject(()=>epochOld.RequestJsonAsync("STALE_EPOCH","{}"),"same-provider old epoch cannot send on new connection");
host.Disconnect();host.DetachRuntime(b);var c=new FakeBackend();host.AttachRuntime(c);Check(c.Connects==0&&!host.IsConnected,"explicit disconnect prevents reconnect after reload");
Check(b.Subscribers==0,"replacement backend releases all host subscriptions");
if(args.Length>0){CollectibleCheck.Run(args[0]);checks+=2;}
Console.WriteLine($"BUSINESS NETWORK: {checks} checks passed");
