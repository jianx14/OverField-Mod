using BilibiliScreenModule;
using Newtonsoft.Json.Linq;
using System.Net;
using System.Text;

internal static class Program
{
    const string BV = "BV1234567890", Other = "BV0987654321";
    static int checks;
    static readonly string Root = Path.Combine(AppContext.BaseDirectory, "verification-runs", Guid.NewGuid().ToString("N"));
    static void Check(bool condition, string message) { if (!condition) throw new Exception("FAIL " + message); checks++; Console.WriteLine("PASS " + message); }
    static void Throws<T>(Action action, string message) where T : Exception { try { action(); } catch (T) { Check(true, message); return; } throw new Exception("Expected " + typeof(T).Name + ": " + message); }
    static async Task ThrowsAsync<T>(Func<Task> action, string message) where T : Exception { try { await action(); } catch (T) { Check(true, message); return; } throw new Exception("Expected " + typeof(T).Name + ": " + message); }
    static string Dir() { string d = Path.Combine(Root, Guid.NewGuid().ToString("N")); Directory.CreateDirectory(d); return d; }
    static JObject View() => JObject.Parse("{\"code\":0,\"data\":{\"bvid\":\""+BV+"\",\"title\":\"Demo &amp; Title\\n\",\"pages\":[{\"page\":1,\"part\":\"Intro\"},{\"page\":2,\"part\":\"Second\\tpart\"}]}}");
    static string Empty => "{\"version\":1,\"entries\":[],\"presets\":{}}";

    public static async Task Main()
    {
        Directory.CreateDirectory(Root);
        string d = Dir(), path = Path.Combine(d, "playlists.json");
        var lib = new PlaylistLibrary(d); lib.Reload();
        Check(lib.Entries.Count == 0 && !File.Exists(path), "missing store loads empty without writing");
        PlaylistEntry a = new(BV, 1, "A"), b = new(Other, 2, "B");
        lib.Add(a); lib.Add(b); lib.Add(a);
        Check(lib.Entries.SequenceEqual(new[] { a, b, a }), "duplicates intentionally preserve repeat order");
        var restored = new PlaylistLibrary(d); restored.Reload();
        Check(restored.Entries.SequenceEqual(lib.Entries), "queue round trips");
        lib.Move(0, 1); Check(lib.Entries.SequenceEqual(new[] { b, a, a }), "move down preserves all entries");
        lib.Move(1, 0); Check(lib.Entries.SequenceEqual(new[] { a, b, a }), "move up preserves all entries");
        lib.RemoveAt(2); Check(lib.Entries.SequenceEqual(new[] { a, b }), "remove selected occurrence");
        lib.SavePreset("旅行"); lib.Clear(); Check(lib.Entries.Count == 0, "clear queue keeps presets");
        lib.LoadPreset("旅行"); Check(lib.Entries.SequenceEqual(new[] { a, b }), "load restores preset copy");
        lib.RemoveAt(1); lib.LoadPreset("旅行"); Check(lib.Entries.Count == 2, "editing loaded queue cannot mutate preset");
        lib.Clear(); lib.Add(b); lib.SavePreset("旅行"); lib.Clear();
        restored.Reload(); restored.LoadPreset("旅行"); Check(restored.Entries.SequenceEqual(new[] { b }), "save existing preset replaces and persists");
        restored.DeletePreset("旅行"); var again = new PlaylistLibrary(d); again.Reload(); Check(again.PresetNames.Count == 0, "delete preset persists");
        Throws<KeyNotFoundException>(() => again.LoadPreset("missing"), "missing preset fails");
        Throws<ArgumentOutOfRangeException>(() => again.Move(10, 0), "move bounds validated");
        Throws<ArgumentException>(() => again.SavePreset("../escape"), "path-like preset rejected");
        Throws<ArgumentException>(() => again.Add(new PlaylistEntry(BV+"\n", 1, "x")), "newline BV rejected");
        Throws<ArgumentException>(() => again.Add(new PlaylistEntry(BV, 0, "x")), "zero page rejected");
        Throws<ArgumentException>(() => again.Add(new PlaylistEntry(BV, 1001, "x")), "too large page rejected");
        Throws<ArgumentException>(() => again.Add(new PlaylistEntry(BV, 1, new string('x',257))), "oversized title rejected");
        Throws<ArgumentException>(() => again.Add(new PlaylistEntry(BV, 1, "bad\ntitle")), "title control chars rejected");
        Check(!Directory.GetFiles(d, "*.tmp").Any(), "successful atomic saves leave no temp files");
        Throws<InvalidOperationException>(() => new PlaylistLibrary("relative"), "relative storage path rejected");
        string limited = Dir(); var caps = new PlaylistLibrary(limited);
        for (int i=0;i<PlaylistLibrary.MaxEntries;i++) caps.Add(a);
        string before = File.ReadAllText(Path.Combine(limited,"playlists.json"));
        Throws<InvalidOperationException>(() => caps.Add(a), "entry count limit enforced");
        Check(caps.Entries.Count == 200 && before == File.ReadAllText(Path.Combine(limited,"playlists.json")), "limit error preserves memory and file");
        caps.Clear(); for(int i=0;i<PlaylistLibrary.MaxPresets;i++) caps.SavePreset("preset"+i);
        Throws<InvalidOperationException>(()=>caps.SavePreset("overflow"), "preset count limit enforced");
        caps.SavePreset("PRESET0"); Check(caps.PresetNames.Count==20,"preset names compare case-insensitively");
        foreach(string bad in new[]{"{",Empty+"{}",Empty.Replace("\"version\":1","\"version\":2"),Empty.Replace("\"entries\":[]","\"entries\":{},\"unexpected\":1"),Empty.Replace("\"version\":1","\"version\":1,\"version\":1"),Empty.Replace("\"entries\":[]","\"entries\":[{\"bvid\":\"x\",\"page\":1,\"title\":\"x\"}]"),""})
        {
            string corrupt = Dir(), p = Path.Combine(corrupt,"playlists.json"); File.WriteAllText(p,bad);
            var broken = new PlaylistLibrary(corrupt);
            Throws<InvalidDataException>(broken.Reload,"malformed/version/schema store rejected");
            Throws<InvalidOperationException>(()=>broken.Clear(),"corrupt store blocks destructive clear");
            Check(File.ReadAllText(p)==bad,"corrupt original bytes preserved");
            File.WriteAllText(p,Empty); broken.Reload(); broken.Add(a); Check(broken.Entries.Count==1,"explicit repair plus reload restores editing");
        }
        string big=Dir(), bigPath=Path.Combine(big,"playlists.json");
        using(var stream=File.Create(bigPath)) stream.SetLength(PlaylistLibrary.MaxFileBytes+1);
        Throws<InvalidDataException>(()=>new PlaylistLibrary(big).Reload(),"oversized file rejected before parse");
        string changed=Dir(), changedPath=Path.Combine(changed,"playlists.json"); var external=new PlaylistLibrary(changed); external.Add(a); File.WriteAllText(changedPath,"corrupt-external");
        Throws<InvalidOperationException>(()=>external.Clear(),"external edit prevents overwrite");
        Check(File.ReadAllText(changedPath)=="corrupt-external" && external.Entries.Count==1,"external corruption leaves disk and memory unchanged");
        string locked=Dir(); var io=new PlaylistLibrary(locked); io.Add(a);
        using(var handle=new FileStream(Path.Combine(locked,"playlists.json"),FileMode.Open,FileAccess.ReadWrite,FileShare.None))
            Throws<IOException>(()=>io.Add(b),"I/O failure surfaces without memory commit");
        Check(io.Entries.Count==1,"failed write does not publish queue");

        Check(PlaylistMetadata.TryParseInput(BV,2,out var id,out var page)&&id==BV&&page==2,"parse BV explicit page");
        Check(PlaylistMetadata.TryParseInput("https://www.bilibili.com/video/"+BV+"/?p=2&share_source=x",1,out id,out page)&&page==2,"URL page wins and tracking query ignored");
        foreach(string bad in new[]{"https://evil.test/video/"+BV,"https://www.bilibili.com.evil/video/"+BV,"https://user@www.bilibili.com/video/"+BV,"http://www.bilibili.com/video/"+BV,"https://www.bilibili.com/video/"+BV+"?p=0","https://www.bilibili.com/video/"+BV+"?p=2&p=1","BV123", "https://b23.tv/short"})
            Check(!PlaylistMetadata.TryParseInput(bad,1,out _,out _),"invalid or noncanonical input rejected");
        Check(!PlaylistMetadata.TryParseInput("https://www.bilibili.com/video/"+BV+"?p=2",0,out _,out _),"zero explicit page never silently ignored");
        using var handler = new FixtureHandler(_ => View().ToString()); using var meta = new PlaylistMetadata(handler);
        meta.SetSession("placeholder-session"); var entry=await meta.ResolveAsync(BV,2);
        Check(entry.Bvid==BV&&entry.Page==2&&entry.Title=="Demo & Title · P2 Second part","view title/entity/part/control parsing");
        Check(handler.LastUri=="https://api.bilibili.com/x/web-interface/view?bvid="+BV&&handler.Cookie=="SESSDATA=placeholder-session","fixed Bilibili API with optional memory-only cookie");
        string save=Dir(); new PlaylistLibrary(save).Add(entry);
        Check(!File.ReadAllText(Path.Combine(save,"playlists.json")).Contains("placeholder-session"),"credentials not persisted in metadata entry");
        meta.SetSession(null); await meta.ResolveAsync(BV); Check(handler.Cookie==null,"clearing auth removes next request cookie");
        Throws<ArgumentException>(()=>meta.SetSession("bad\r\nvalue"),"cookie header injection rejected");
        await ThrowsAsync<InvalidDataException>(()=>meta.ResolveAsync(BV,3),"actual page count checked");
        await ThrowsAsync<ArgumentException>(()=>meta.ResolveAsync(BV,0),"resolve validates input before HTTP");
        using(var error=new PlaylistMetadata(new FixtureHandler(_=>"{\"code\":-404,\"message\":\"untrusted-secret\"}")))
            await ThrowsAsync<InvalidOperationException>(()=>error.ResolveAsync(BV),"API error handled without using remote message");
        using(var malformed=new PlaylistMetadata(new FixtureHandler(_=>"not-json")))
            await ThrowsAsync<InvalidOperationException>(()=>malformed.ResolveAsync(BV),"malformed HTTP payload rejected");
        using(var oversized=new PlaylistMetadata(new FixtureHandler(_=>new string('x',PlaylistMetadata.MaxResponseBytes+1))))
            await ThrowsAsync<InvalidDataException>(()=>oversized.ResolveAsync(BV),"bounded metadata response");
        var data=(JObject)View()["data"]!; data["title"]=new string('a',1000); Check(PlaylistMetadata.ReadEntry(data,BV,1).Title.Length<=256,"long metadata title bounded");
        data=(JObject)View()["data"]!; data["bvid"]=Other; Throws<InvalidDataException>(()=>PlaylistMetadata.ReadEntry(data,BV,1),"mismatched metadata BV rejected");
        data=(JObject)View()["data"]!; data["title"]=123; Throws<InvalidDataException>(()=>PlaylistMetadata.ReadEntry(data,BV,1),"nonstring title rejected");
        using(var canceled=new CancellationTokenSource()) { canceled.Cancel(); int calls=handler.Calls; await ThrowsAsync<OperationCanceledException>(()=>meta.ResolveAsync(BV,1,canceled.Token),"pre-cancellation propagated"); Check(handler.Calls==calls,"pre-cancel sends no request"); }
        using(var waiting=new WaitingHandler()) using(var pendingMeta=new PlaylistMetadata(waiting)) using(var cancel=new CancellationTokenSource())
        { var task=pendingMeta.ResolveAsync(BV,1,cancel.Token); await waiting.Started.Task; cancel.Cancel(); await ThrowsAsync<OperationCanceledException>(()=>task,"in-flight HTTP cancellation propagated"); }
        using(var waiting=new WaitingHandler())
        { var pendingMeta=new PlaylistMetadata(waiting); var task=pendingMeta.ResolveAsync(BV); await waiting.Started.Task; pendingMeta.Dispose(); await ThrowsAsync<OperationCanceledException>(()=>task,"dispose cancels metadata request"); Throws<ObjectDisposedException>(()=>pendingMeta.SetSession(null),"disposed service rejects use"); }
        Console.WriteLine($"BILIBILI PLAYLIST: {checks} checks passed");
    }
    sealed class FixtureHandler : HttpMessageHandler
    {
        readonly Func<HttpRequestMessage,string> fixture; public int Calls; public string? Cookie, LastUri;
        public FixtureHandler(Func<HttpRequestMessage,string> fixture)=>this.fixture=fixture;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        { Calls++; LastUri=request.RequestUri!.AbsoluteUri; Cookie=request.Headers.TryGetValues("Cookie",out var c)?c.Single():null; return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(fixture(request),Encoding.UTF8,"application/json")}); }
    }
    sealed class WaitingHandler : HttpMessageHandler
    {
        public readonly TaskCompletionSource<bool> Started=new(TaskCreationOptions.RunContinuationsAsynchronously);
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken token)
        { Started.TrySetResult(true); await Task.Delay(Timeout.Infinite,token); throw new Exception("unreachable"); }
    }
}
