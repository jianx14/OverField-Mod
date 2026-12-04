using System.Net;
using System.Net.Http.Headers;
using OverField.PrivateServer;

internal static class Program
{
    static int checks, requests;
    static byte[] Image(int size = 32) { var b = new byte[size]; "RIFF"u8.CopyTo(b); "WEBP"u8.CopyTo(b.AsSpan(8)); System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)(size - 8)); return b; }
    static void Check(bool ok, string name) { if (!ok) throw new Exception(name); checks++; Console.WriteLine("PASS " + name); }
    static OFSFClient Client(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) => new("https://realm.invalid:4433", "unused-account.json", null, () => new Handler(send));
    static HttpResponseMessage Response(HttpStatusCode status = HttpStatusCode.OK, byte[]? bytes = null, string type = "image/webp", long? length = null)
    {
        var result = new HttpResponseMessage(status) { Content = new ByteArrayContent(bytes ?? Image()) };
        result.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        if (length.HasValue) result.Content.Headers.ContentLength = length;
        return result;
    }
    static async Task Fails(OFSFClient client, string path, string name, CancellationToken ct = default)
    {
        try { await client.GetPhotoAsync(path,ct); throw new Exception("accepted " + name); }
        catch (InvalidOperationException e) { Check(e.InnerException == null && !e.Message.Contains("secret"), name); }
    }
    static async Task Main()
    {
        using (var c = Client((request,ct) => { requests++; Check(request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath == "/private/photos/7" && request.Headers.Host == "realm.invalid:4433" && request.Headers.Authorization == null && !request.Headers.Contains("Cookie"), "bounded public request targets configured authority without credentials"); return Task.FromResult(Response()); }))
        {
            Check((await c.GetPhotoAsync("/private/photos/7",default))!.SequenceEqual(Image()), "original media preserved");
            foreach(var path in new[] { "/private/photos/0", "/private/photos/01", "/private/photos/-1", "/private/photos/9223372036854775808", "/private/photos/7?secret=x", "/private/photos/7/", "/private/photos/../7", "https://other.invalid/private/photos/7", "/local/v1/accounts/login", "/private/photos/7\n" }) await Fails(c,path,"reject path " + path.Replace("\n","\\n"));
            Check(requests == 1,"invalid paths never reach transport");
        }
        using (var c = Client((request,ct) => { Check(request.RequestUri!.AbsolutePath == "/private/photos/thumb/9223372036854775807", "thumb and maximum signed code accepted"); return Task.FromResult(Response()); })) await c.GetPhotoAsync("/private/photos/thumb/9223372036854775807",default);
        using (var c = Client((r,t) => Task.FromResult(Response(HttpStatusCode.NotFound)))) Check(await c.GetPhotoAsync("/private/photos/1",default) == null,"404 maps to absent photo");
        foreach(var response in new[] { Response(HttpStatusCode.Redirect), Response(HttpStatusCode.ServiceUnavailable), Response(type:"text/html"), Response(bytes:new byte[32]), Response(length:2097153), Response(length:100), Response(bytes:Image(2097153)) })
        { using var c = Client((r,t) => Task.FromResult(response)); await Fails(c,"/private/photos/1","reject status/type/framing/size " + checks); }
        foreach (var size in new[] { 32, 2097153 })
        {
            using var c = Client((r,t) => { var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new NonSeekable(Image(size))) }; response.Content.Headers.ContentType = new MediaTypeHeaderValue("image/webp"); return Task.FromResult(response); });
            if (size == 32) Check((await c.GetPhotoAsync("/private/photos/1",default))!.Length == size,"streamed media without length accepted within bound");
            else await Fails(c,"/private/photos/1","actual streaming limit enforced without declared length");
        }
        using (var c = Client((r,t) => { var response = Response(); response.Content.Headers.ContentEncoding.Add("gzip"); return Task.FromResult(response); })) await Fails(c,"/private/photos/1","encoded media rejected");
        using (var c = Client((r,t) => throw new IOException("secret server details"))) await Fails(c,"/private/photos/1","redact transport failure");
        using (var c = Client(async (r,t) => { await Task.Delay(Timeout.Infinite,t); return Response(); })) { using var ct = new CancellationTokenSource(20); await Fails(c,"/private/photos/1","caller cancellation reaches media request",ct.Token); }
        using (var c = Client((r,t) => { var res = Response(bytes:Image(2097152)); return Task.FromResult(res); })) Check((await c.GetPhotoAsync("/private/photos/1",default))!.Length == 2097152,"exact 2MiB boundary accepted");
        Console.WriteLine("RESULT " + checks + " checks passed; fake media HTTP transport only, no account/game/remote access.");
    }
    sealed class NonSeekable(byte[] bytes) : Stream
    {
        readonly MemoryStream inner = new(bytes);
        public override bool CanRead => true; public override bool CanSeek => false; public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException(); public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer,int offset,int count) => inner.Read(buffer,offset,count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct = default) => inner.ReadAsync(buffer,ct);
        public override void Flush() { } public override long Seek(long offset,SeekOrigin origin) => throw new NotSupportedException(); public override void SetLength(long value) => throw new NotSupportedException(); public override void Write(byte[] buffer,int offset,int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
    }
    sealed class Handler(Func<HttpRequestMessage,CancellationToken,Task<HttpResponseMessage>> send) : HttpMessageHandler
    { protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request,cancellationToken); }
}
