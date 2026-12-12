using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LocalHomeModule;

static class TrafficChecks
{
    static void Deliver(HomeRuntime target,string[] frames) { foreach(var f in frames.Reverse()) target.ReceiveForTest("owner",f); }
    static int Bytes(string[] frames)=>frames.Sum(Encoding.UTF8.GetByteCount);
    static HomeRuntime Sender(int count=1000)
    {
        var h=new HomeRuntime {Items=Enumerable.Range(1,count).Select(i=>new Placement(i,12,i*.137f,i*.251f,0,i*.07f)).ToArray()};
        h.UpsertMechanism(new("A","A","track",new(),null,new[]{1},new[]{new MechanismPoint(),new MechanismPoint(100,0,0)},Duration:10));
        h.TickForTest(); return h;
    }
    static void Flush(HomeRuntime h) { h.ReadyPublish();h.TickForTest(); }
    public static void Run(Action<string,Action> test,Action<bool,string> check)
    {
        test("traffic actual source full compression, clock bytes and idle silence",()=>{
            var s=Sender();var full=s.Published.Last();var p=HomeRuntime.DecodeForTest(full);
            var oldPacket=new {Revision=p.GetProperty("Revision"),Nodes=p.GetProperty("Nodes"),Items=p.GetProperty("Items"),Starts=p.GetProperty("Starts"),Frozen=p.GetProperty("Frozen")};
            string oldData=Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(oldPacket));
            int oldCount=(oldData.Length+6999)/7000;
            int legacy=Enumerable.Range(0,oldCount).Sum(i=>Encoding.UTF8.GetByteCount("LHM1:"+JsonSerializer.Serialize(new {Batch=new string('a',32),Index=i,Count=oldCount,Data=oldData.Substring(i*7000,Math.Min(7000,oldData.Length-i*7000))})));
            s.StartMechanisms();Flush(s);var clock=s.Published.Last();var c=HomeRuntime.DecodeForTest(clock);
            check(!c.TryGetProperty("Nodes",out _)&&!c.TryGetProperty("Items",out _),"clock repeats baseline");
            check(c.GetProperty("BaseRevision").GetInt64()==p.GetProperty("Revision").GetInt64(),"clock base changed");
            check(Bytes(full)<legacy && Bytes(clock)<Bytes(full)/5,"insufficient byte reduction");
            int count=s.Published.Count;for(int i=0;i<100;i++) Flush(s);check(s.Published.Count==count,"idle sent payload");
            s.ProbeDueForTest();Flush(s);check(s.Published.Last().Single().StartsWith("LHMH1:"),"no small revision probe");
            Console.WriteLine($"BYTES 1000 items legacy-full={legacy}, compressed-full={Bytes(full)}, clock={Bytes(clock)}, idle-probe={Bytes(s.Published.Last())}");
        });
        test("traffic missing baseline requests full, retries and accepts recovery",()=>{
            var s=Sender();s.StartMechanisms();Flush(s);var clock=s.Published.Last();var r=new HomeRuntime();Deliver(r,clock);
            check(r.RemoteCount==0,"unknown baseline committed");r.TickForTest();check(r.RequestedForTest,"no recovery request");
            r.ClearRequestForTest();r.TickForTest();check(r.RequestedForTest,"recovery did not retry");
            s.ForceMechanismSnapshot();Flush(s);Deliver(r,s.Published.Last());check(r.RemoteCount==1,"full recovery failed");
            r.ClearRequestForTest();r.TickForTest();check(!r.RequestedForTest,"recovery did not clear");
            Deliver(r,clock);check(r.RemoteRevision("owner")==s.MechanismRevisionForTest,"stale clock rollback");
        });
        test("traffic probes recover totally lost initial full and final clock",()=>{
            var s=Sender();var r=new HomeRuntime();s.ProbeDueForTest();Flush(s);Deliver(r,s.Published.Last());r.TickForTest();check(r.RequestedForTest,"lost initial full undetected");
            s.ForceMechanismSnapshot();Flush(s);Deliver(r,s.Published.Last());long before=r.RemoteRevision("owner");
            s.StartMechanisms();Flush(s);s.ProbeDueForTest();Flush(s);r.ClearRequestForTest();Deliver(r,s.Published.Last());r.TickForTest();check(r.RequestedForTest,"lost last clock undetected");
            s.ForceMechanismSnapshot();Flush(s);Deliver(r,s.Published.Last());check(r.RemoteRevision("owner")>before,"final clock recovery failed");
        });
        test("traffic partial network loss and clock reordering remain atomic",()=>{
            var s=Sender();var full=s.Published.Last();check(full.Length>1,"fixture not fragmented");var r=new HomeRuntime();r.ReceiveForTest("owner",full[0]);r.AgeChunk("owner",11);r.TickForTest();check(r.RequestedForTest&&r.RemoteCount==0,"partial loss not requested");
            s.ForceMechanismSnapshot();Flush(s);Deliver(r,s.Published.Last());s.StartMechanisms();Flush(s);var first=s.Published.Last();s.EndMechanisms();Flush(s);var last=s.Published.Last();Deliver(r,last);long rev=r.RemoteRevision("owner");Deliver(r,first);check(r.RemoteRevision("owner")==rev,"out of order clock rolled back");
        });
        test("traffic newer recovery watermark survives an older valid clock",()=>{
            var s=Sender();var r=new HomeRuntime();Deliver(r,s.Published.Last());s.StartMechanisms();Flush(s);var older=s.Published.Last();
            s.EndMechanisms();Flush(s);s.ProbeDueForTest();Flush(s);Deliver(r,s.Published.Last());Deliver(r,older);r.TickForTest();check(r.RequestedForTest,"older clock cleared newer recovery watermark");
            s.ForceMechanismSnapshot();Flush(s);Deliver(r,s.Published.Last());r.ClearRequestForTest();r.TickForTest();check(!r.RequestedForTest,"watermark not cleared by newer full");
        });
        test("traffic successful in-flight send preserves concurrent newer full",()=>{
            var s=Sender();var pending=new TaskCompletionSource<bool>();s.NextPublish=pending.Task;s.StartMechanisms();Flush(s);int sent=s.Published.Count;
            s.ForceMechanismSnapshot();Flush(s);check(s.Published.Count==sent,"parallel send");pending.SetResult(true);s.NextPublish=Task.FromResult(true);Flush(s);
            var p=HomeRuntime.DecodeForTest(s.Published.Last());check(p.TryGetProperty("Nodes",out _)&&p.GetProperty("Revision").GetInt64()==s.MechanismRevisionForTest,"newer full flag lost");
        });
        test("traffic corrupt compressed data, metadata and expansion bombs rejected",()=>{
            var s=Sender(2);var f=JsonSerializer.Deserialize<JsonElement>(s.Published.Last()[0][5..]);string data=f.GetProperty("Data").GetString()!,digest=f.GetProperty("Digest").GetString()!;
            string Frame(string d,string hash,string encoding="deflate")=>"LHM1:"+JsonSerializer.Serialize(new {Batch=Guid.NewGuid().ToString("N"),Index=0,Count=1,Data=d,Encoding=encoding,Digest=hash});
            var r=new HomeRuntime();r.ReceiveForTest("owner",Frame(data[..^4],digest));r.ReceiveForTest("owner",Frame(data,digest,"unknown"));check(r.RemoteCount==0,"corrupt/truncated data committed");
            using var stream=new MemoryStream();using(var zip=new DeflateStream(stream,CompressionLevel.SmallestSize,true)) {var bomb=new byte[1500001];zip.Write(bomb);}
            byte[] bytes=stream.ToArray();r.ReceiveForTest("owner",Frame(Convert.ToBase64String(bytes),Convert.ToHexString(SHA256.HashData(bytes))));check(r.RemoteCount==0,"expansion bomb committed");
        });
    }
}
