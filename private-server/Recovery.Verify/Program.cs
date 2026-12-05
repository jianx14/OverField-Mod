using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Reflection;
using System.Text;
using System.Threading.Channels;
using OverField.PrivateServer;

int checks=0;
void Check(bool ok,string name){if(!ok)throw new Exception(name);Console.WriteLine("PASS "+name);checks++;}
async Task Fails<T>(Task t) where T:Exception {try{await t;throw new Exception("expected "+typeof(T).Name);}catch(T){}}
Task<OFSFEndpoint> Selection(OFSFClient c)=>(Task<OFSFEndpoint>)typeof(OFSFClient).GetField("selection",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(c)!;
const string pin="7ffe4631eefc89a9252f1173d1b7e6b36ae0994da5c9eb9d18a64ca198a3ec36";
string[] links={"https://127.0.0.1:1001#ofsf="+pin,"https://127.0.0.1:1002#ofsf="+pin};
string account=Path.Combine(AppContext.BaseDirectory,"ofsf-recovery-"+Guid.NewGuid().ToString("N")+".json");
await File.WriteAllTextAsync(account,"{\"username\":\"offline-test\",\"password\":\"offline-secret\"}");
try
{
 int runs=0,posts=0;var hosts=new List<string>();var gate=new TaskCompletionSource<OFSFEndpoint>(TaskCreationOptions.RunContinuationsAsynchronously);
 Task<OFSFEndpoint> Select(IReadOnlyList<string> input,Action<string>? log,CancellationToken ct)
 {Interlocked.Increment(ref runs);Check(input.SequenceEqual(links),"retry retains exact pinned candidate group");return runs==1?Task.FromException<OFSFEndpoint>(new IOException("offline probe failure")):gate.Task;}
 using(var client=new OFSFClient(links[0],account,null,()=>new Handler(req=>{posts++;hosts.Add(req.RequestUri!.Authority);return Receipt();}),links,Select))
 {
  await Fails<IOException>(Selection(client));Check(posts==0,"initial discovery failure sends no POST");
  var a=client.LoginAsync();var b=client.LoginAsync();
  while(Volatile.Read(ref runs)<2)await Task.Yield();
  Check(runs==2&&!a.IsCompleted&&!b.IsCompleted,"explicit retry concurrent callers share one pending discovery");
  gate.SetResult(OFSFEndpoint.Parse(links[1]));await Task.WhenAll(a,b);
  Check(posts==4,"two explicit logins each send login and launch once");
  await client.LoginAsync();Check(runs==2&&hosts.All(s=>s=="127.0.0.1:1002"),"successful selection remains fixed for later login POSTs");
 }
 runs=0;
 using(var client=new OFSFClient(links[0],account,null,()=>new Handler(_=>throw new IOException("secret token uid")),links,(_,_,_)=>{runs++;return Task.FromResult(OFSFEndpoint.Parse(links[1]));}))
 {await Selection(client);await Fails<IOException>(client.LoginAsync());await Fails<IOException>(client.LoginAsync());Check(runs==1,"account IO failure never reselects or replays POST internally");}
 runs=0;posts=0;
 using(var client=new OFSFClient(links[0],account,null,()=>new Handler(_=>{posts++;return Receipt();}),links,(_,_,_)=>{runs++;return Task.FromCanceled<OFSFEndpoint>(new CancellationToken(true));}))
 {await Fails<OperationCanceledException>(Selection(client));await Fails<OperationCanceledException>(client.LoginAsync());Check(runs==1&&posts==0,"canceled discovery is not reset and sends no POST");}
 var logs=new List<string>();using(var client=new OFSFClient(links[0],account,s=>logs.Add(s)))
 {
  using var cts=new CancellationTokenSource();var plain=new Wire();var remote=new Wire();var relay=client.RelayAsync(plain,remote,cts.Token);
  await plain.ReadStarted.Task;await remote.ReadStarted.Task;
  Check(plain.LastToken.CanBeCanceled&&remote.LastToken.CanBeCanceled,"duplex reads share cancellable session lifetime");
  // Assert no private per-read timeout token: the exact session token is passed to Pump reads.
  var source=new Wire();using var pumpCancel=new CancellationTokenSource();var pump=OFSFClient.PumpAsync(source,new MemoryStream(),pumpCancel.Token);await source.ReadStarted.Task;
  Check(source.LastToken==pumpCancel.Token,"idle read uses exact caller token without 150-second direction timeout");pumpCancel.Cancel();await Fails<OperationCanceledException>(pump);
  plain.Input.Writer.TryWrite(new byte[]{1,2,3});await remote.Wrote.Task.WaitAsync(TimeSpan.FromSeconds(2));
  Check(!relay.IsCompleted&&!remote.LastToken.IsCancellationRequested,"one direction traffic leaves quiet peer alive");
  remote.Input.Writer.TryWrite(Array.Empty<byte>());try{await relay.WaitAsync(TimeSpan.FromSeconds(2));}catch(OperationCanceledException){}
  Check(plain.Closed&&remote.Closed,"EOF closes both relay streams promptly");
  Check(logs.Any(s=>s=="[Bridge] stage=relay direction=downstream end=EOF"),"EOF direction diagnosed");
  var left=new Wire();var right=new Wire();using var cancel=new CancellationTokenSource();var active=client.RelayAsync(left,right,cancel.Token);await left.ReadStarted.Task;cancel.Cancel();await Fails<OperationCanceledException>(active.WaitAsync(TimeSpan.FromSeconds(2)));
  Check(left.Closed&&right.Closed,"external cancellation closes both streams promptly");
  var fault=new Wire(){Failure=new IOException("secret token uid raw body")};try{await client.RelayDirectionAsync(fault,new MemoryStream(),"upstream",default);}catch(IOException){}
  Check(logs.Last()=="[Bridge] stage=relay direction=upstream error=IOException"&&logs.All(s=>!s.Contains("secret")&&!s.Contains("uid")&&!s.Contains("token")),"IO diagnostics reveal type and phase without raw message or identity");
 }
 // Account failures must identify the boundary without logging exception text or identity.
 void AccountLogCheck(List<string> entries,string expectedStage,string label)
 {
  var diagnostics=entries.Where(s=>s.StartsWith("[Account] ")).ToArray();
  Check(diagnostics.Length>0 && diagnostics.All(s=>Regex.IsMatch(s,@"\A\[Account\] stage="+expectedStage+@" error=[A-Za-z0-9_]+ hresult=[A-F0-9]{8}( socket=[A-Za-z0-9_]+)?\z")),label+" stage and bounded diagnostic schema");
  Check(entries.All(s=>!new[]{"offline-test","offline-secret",account,"RAW_REMOTE_BODY","RAW_EXCEPTION_MESSAGE","oft_","ofp_"}.Any(secret=>s.Contains(secret,StringComparison.Ordinal))),label+" hides credentials, file path, ticket, uid and exception message");
 }
 var accountLogs=new List<string>();int accountPosts=0;
 using(var client=new OFSFClient(links[0],account+".missing",s=>accountLogs.Add(s),()=>new Handler(_=>{accountPosts++;return Receipt();})))
 {
  await Fails<FileNotFoundException>(client.LoginAsync());
  AccountLogCheck(accountLogs,"account-file-read","missing account file");
  Check(accountPosts==0&&accountLogs.Any(s=>s.Contains("error=FileNotFoundException")),"file read failure remains pre-POST and reports type");
 }
 accountLogs.Clear();accountPosts=0;
 var socketFailure=new SocketException((int)SocketError.ConnectionReset);
 var outerFailure=new IOException("RAW_EXCEPTION_MESSAGE offline-test offline-secret "+account+" RAW_REMOTE_BODY",socketFailure);
 using(var client=new OFSFClient(links[0],account,s=>accountLogs.Add(s),()=>new Handler(_=>{accountPosts++;throw outerFailure;})))
 {
  await Fails<IOException>(client.LoginAsync());
  AccountLogCheck(accountLogs,"account-login","login transport inner SocketException");
  Check(accountPosts==1,"login IOException sends one POST without launch or replay");
  Check(accountLogs.Contains("[Account] stage=account-login error=IOException hresult="+outerFailure.HResult.ToString("X8")) && accountLogs.Contains("[Account] stage=account-login error=SocketException hresult="+socketFailure.HResult.ToString("X8")+" socket=ConnectionReset"),"login failure preserves outer and socket type/code/HResult chain");
 }
 accountLogs.Clear();var paths=new List<string>();
 using(var client=new OFSFClient(links[0],account,s=>accountLogs.Add(s),()=>new Handler(request=>
 {
  paths.Add(request.RequestUri!.AbsolutePath);
  if(paths.Count==1)return Receipt();
  throw new IOException("RAW_EXCEPTION_MESSAGE offline-test offline-secret "+account+" RAW_REMOTE_BODY",new SocketException((int)SocketError.ConnectionAborted));
 })))
 {
  await Fails<IOException>(client.LoginAsync());
  AccountLogCheck(accountLogs,"game-ticket","launch transport failure");
  Check(paths.SequenceEqual(new[]{"/local/v1/accounts/login","/local/v1/accounts/launch"}),"launch IOException sends login then launch once without replay");
  Check(accountLogs.Any(s=>s.Contains("error=SocketException")&&s.EndsWith("socket=ConnectionAborted")),"launch failure preserves socket cause code");
 }
 foreach(bool badLaunch in new[]{false,true})
 {
  accountLogs.Clear();paths.Clear();
  using var client=new OFSFClient(links[0],account,s=>accountLogs.Add(s),()=>new Handler(request=>
  {
   paths.Add(request.RequestUri!.AbsolutePath);
   return !badLaunch || paths.Count==2
    ? new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent("{\"realm\":\"RAW_REMOTE_BODY offline-test offline-secret\",\"slot\":\"ofp_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"ticket\":\"oft_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}",Encoding.UTF8,"application/json")}
    : Receipt();
  }));
  await Fails<InvalidOperationException>(client.LoginAsync());
  AccountLogCheck(accountLogs,badLaunch?"ticket-response":"login-response",badLaunch?"invalid launch response":"invalid login response");
  Check(paths.Count==(badLaunch?2:1),"invalid "+(badLaunch?"launch":"login")+" receipt stops without replay");
 }
 accountLogs.Clear();accountPosts=0;
 using(var client=new OFSFClient(links[0],account,s=>accountLogs.Add(s),()=>new Handler(_=>{accountPosts++;return Receipt();}),links,(_,_,_)=>Task.FromCanceled<OFSFEndpoint>(new CancellationToken(true))))
 {
  await Fails<OperationCanceledException>(Selection(client));await Fails<OperationCanceledException>(client.LoginAsync());
  AccountLogCheck(accountLogs,"node-selection","canceled node selection");
  Check(accountPosts==0,"canceled node selection diagnostic occurs before any credential POST");
 }
 Console.WriteLine($"ALL {checks} RECOVERY CHECKS PASSED");
}
finally{File.Delete(account);}
static HttpResponseMessage Receipt()=>new(HttpStatusCode.OK){Content=new StringContent("{\"realm\":\"overfield-local-v1\",\"slot\":\"ofp_aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\",\"ticket\":\"oft_bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb\"}",Encoding.UTF8,"application/json")};
sealed class Handler(Func<HttpRequestMessage,HttpResponseMessage> send):HttpMessageHandler {protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)=>Task.FromResult(send(request));}
sealed class Wire:Stream
{
 public readonly Channel<byte[]> Input=Channel.CreateUnbounded<byte[]>();public readonly TaskCompletionSource ReadStarted=new(TaskCreationOptions.RunContinuationsAsynchronously),Wrote=new(TaskCreationOptions.RunContinuationsAsynchronously);public CancellationToken LastToken{get;private set;}public bool Closed;public Exception? Failure;
 public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default){LastToken=ct;ReadStarted.TrySetResult();if(Failure!=null)throw Failure;var bytes=await Input.Reader.ReadAsync(ct);bytes.CopyTo(buffer);return bytes.Length;}
 public override ValueTask WriteAsync(ReadOnlyMemory<byte> b,CancellationToken ct=default){ct.ThrowIfCancellationRequested();Wrote.TrySetResult();return ValueTask.CompletedTask;}
 protected override void Dispose(bool d){Closed=true;base.Dispose(d);}public override bool CanRead=>true;public override bool CanWrite=>true;public override bool CanSeek=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}public override void Flush(){}public override int Read(byte[] b,int o,int c)=>throw new NotSupportedException();public override void Write(byte[] b,int o,int c)=>throw new NotSupportedException();public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long v)=>throw new NotSupportedException();
}
