using System.Text;
using OverField.PrivateServer;

internal static class PacketTests
{
    static byte[] Cat(params byte[][] arrays) => arrays.SelectMany(a=>a).ToArray();
    static byte[] V(ulong n) { var b=new List<byte>(); do { var x=(byte)(n&127); n>>=7; b.Add((byte)(x|(n==0?0:128))); } while(n!=0); return b.ToArray(); }
    static byte[] N(int f, ulong n) => Cat(V((ulong)f<<3), V(n));
    static byte[] B(int f, byte[] b) => Cat(V(((ulong)f<<3)|2),V((ulong)b.Length),b);
    static byte[] Frame(int id, byte[] body, ulong flag=0) {
        var h=Cat(N(1,987654321),N(2,(ulong)id),N(3,flag),N(4,(ulong)body.Length));
        return Cat(new[]{(byte)(h.Length>>8),(byte)h.Length},h,body);
    }
    internal static void Run(Action<bool,string> check)
    {
        var secret=Encoding.UTF8.GetBytes("SECRET uid-987654321 nickname ticket chat contents");
        var data=Cat(N(1,15),N(23,4),B(22,secret),B(22,new byte[]{255,255,255}),B(100,secret));
        var scene=Frame(1016,Cat(N(1,0),B(2,data)));
        var channel=Frame(1202,Cat(N(1,0),N(2,15),N(3,4),B(20,secret)));
        var sync=Frame(1208,Cat(B(2,secret),B(2,secret),B(2,secret)));
        var other=Frame(9999,secret);
        var packed=Frame(1016,secret,1);
        var all=Cat(other,scene,channel,sync,packed,other,scene);
        var expected=new[]{
            "[SceneWire] SceneData scene=15 channel=4 players=2",
            "[SceneWire] ChangeChannel status=0 scene=15 channel=4",
            "[SceneWire] SceneSync entries=3",
            "[SceneWire] msg=1016 payload=not-inspected",
            "[SceneWire] SceneData scene=15 channel=4 players=2"};
        var logs=new List<string>(); var observer=new ScenePacketDiagnostics(logs.Add);
        var original=all.ToArray(); observer.Feed(all);
        check(logs.SequenceEqual(expected),"wire coalesced scene/channel/sync frames report only numeric summaries");
        check(all.SequenceEqual(original),"wire observer never mutates input bytes");
        check(!logs.Any(s=>s.Contains("SECRET")||s.Contains("987654321")||s.Contains("nickname")||s.Contains("ticket")||s.Contains("contents")),"wire player records and packet/account identifiers never reach logs");
        var ok=true;
        for(int seed=0;seed<100;seed++) {
            logs.Clear(); observer=new(logs.Add); var random=new Random(seed); var pos=0;
            while(pos<all.Length) { var n=Math.Min(all.Length-pos,random.Next(1,43)); observer.Feed(all.AsSpan(pos,n)); pos+=n; }
            ok &= logs.SequenceEqual(expected);
        }
        check(ok,"wire 100 randomized TCP fragment schedules match coalesced results");
        logs.Clear(); observer=new(logs.Add);
        foreach(var value in all) observer.Feed(new[]{value});
        check(logs.SequenceEqual(expected),"wire bytewise prefix/header/body fragmentation remains aligned");
        logs.Clear(); observer=new(logs.Add); observer.Feed(scene.AsSpan(0,scene.Length-1));
        check(logs.Count==0,"wire incomplete frame never reports prematurely");
        observer.Feed(scene.AsSpan(scene.Length-1)); check(logs.Count==1,"wire final fragment completes once");
        logs.Clear(); observer=new(logs.Add); observer.Feed(packed); observer.Feed(scene);
        check(logs.SequenceEqual(new[]{expected[3],expected[0]}),"wire compressed payload skipped without losing next frame boundary");
        logs.Clear(); observer=new(logs.Add);
        for(int i=0;i<140;i++) observer.Feed(scene);
        check(logs.Count==120,"wire report budget is bounded at 120 summaries");
        var malformed=new[]{
            new byte[]{0,0},new byte[]{255,255},new byte[]{0,1,255},
            Frame(1016,new byte[]{0}),Frame(1016,new byte[]{18,127,0}),
            Frame(1016,B(2,new byte[]{10,255,255,255,255,255,255,255,255,255,2})),
            Frame(1208,new byte[]{11}),Frame(1202,new byte[]{8,255,255,255,255,255,255,255,255,255,2})
        };
        foreach(var input in malformed) { observer=new(_=>{}); observer.Feed(input); observer.Feed(scene); }
        check(true,"wire malformed length/key/varint/truncated payload inputs never throw");
        var rng=new Random(207); for(int i=0;i<500;i++) {
            var bytes=new byte[rng.Next(0,500)]; rng.NextBytes(bytes);
            observer=new(_=>{}); observer.Feed(bytes); observer.Feed(scene);
        }
        check(true,"wire 500 arbitrary input streams never escape observer");
        observer=new(_=>throw new Exception("SECRET logger")); observer.Feed(scene); observer.Feed(scene);
        observer=new(null); observer.Feed(new byte[]{255,255}); observer.Feed(scene);
        check(true,"wire null or throwing logger cannot interrupt forwarding");
        logs.Clear(); observer=new(logs.Add); observer.Feed(new byte[]{0,0}); observer.Feed(scene);
        check(logs.Count==0,"wire invalid framing permanently disables observer rather than resynchronizing player bytes");
    }
}
