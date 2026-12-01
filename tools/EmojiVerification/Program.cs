using EmojiModule;
using Chat.Protocol;
using System.IO.Compression;
using System.Security.Cryptography;

string root = Path.GetFullPath(Path.Combine("artifacts", "emoji-verification-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(root);
int checks = 0;
void Check(bool ok, string text) { if (!ok) throw new Exception(text); checks++; Console.WriteLine("PASS " + text); }
byte[] Png()
{
    using var file = new MemoryStream();
    file.Write(new byte[]{137,80,78,71,13,10,26,10});
    void Chunk(string type, byte[] data)
    {
        byte[] t = System.Text.Encoding.ASCII.GetBytes(type);
        void U32(uint n) { file.WriteByte((byte)(n>>24)); file.WriteByte((byte)(n>>16)); file.WriteByte((byte)(n>>8)); file.WriteByte((byte)n); }
        U32((uint)data.Length); file.Write(t); file.Write(data);
        uint crc=0xffffffff;
        foreach(byte b in t.Concat(data)) { crc ^= b; for(int i=0;i<8;i++) crc=(crc>>1)^((crc&1)!=0?0xedb88320u:0); }
        U32(crc^0xffffffff);
    }
    Chunk("IHDR", new byte[]{0,0,0,1,0,0,0,1,8,6,0,0,0});
    using var zipped=new MemoryStream(); using(var z=new ZLibStream(zipped,CompressionLevel.Optimal,true)) z.Write(new byte[]{0,255,0,0,255});
    Chunk("IDAT",zipped.ToArray()); Chunk("IEND",Array.Empty<byte>()); return file.ToArray();
}
byte[] image=Png();
Check(EmojiValidation.TryValidate(image,out _), "valid image");
var store=new EmojiStore(root); string hash=EmojiStore.Hash(image);
store.Cache(hash,image);
Check(store.Read(hash)!.SequenceEqual(image), "resource cache roundtrip");
Check(store.Items.Count==0,"cache is not selectable without catalog");
var entry=new EmojiStore.Item{Hash=hash,Name="hello"};
store.ReplaceCatalog(new[]{entry}); store=new EmojiStore(root);
Check(store.Items.Count==1 && store.Read(hash)!=null,"catalog persists after reload");
Check(!EmojiStore.ValidHash("../evil") && !EmojiStore.ValidHash(hash.ToUpperInvariant()),"canonical hash only");
try { store.Cache(hash, new byte[]{1,2}); throw new Exception("bad hash accepted"); } catch(InvalidDataException) { checks++; }
try { store.ReplaceCatalog(new[]{entry,entry}); throw new Exception("duplicate accepted"); } catch(InvalidDataException) { checks++; }
Check(new EmojiStore(root).Items.Count==1,"failed replacement preserves catalog");
string cached=Path.Combine(root,hash+".image"); File.WriteAllBytes(cached,new byte[]{1,2,3});
Check(store.Read(hash)==null,"tampered cache rejected");
store.Cache(hash,image); Check(store.Read(hash)!=null,"cache repaired");
store.ReplaceCatalog(Array.Empty<EmojiStore.Item>()); Check(new EmojiStore(root).Items.Count==0,"remote removal persists");
string resourceFolder=Path.Combine(root,"Resources","emoji"); Directory.CreateDirectory(resourceFolder); File.WriteAllBytes(Path.Combine(resourceFolder,"hello.png"),image);
await ResourceClientVerification.Run(image, Check);
await EmojiTransportVerification.Run(Check);
if(args.Length>0)
{
    using var token=new CancellationTokenSource(TimeSpan.FromSeconds(90));
    var catalog=await ResourceClient.GetCatalogAsync(new[]{"127.0.0.1:1",args[0]},token.Token);
    Check(catalog.Items.Count>0,"real server catalog with fallback");
    foreach(var item in catalog.Items) { var bytes=await ResourceClient.GetImageAsync(catalog,item,token.Token); store.Cache(item.Hash,bytes); }
    store.ReplaceCatalog(catalog.Items.Select(x=>new EmojiStore.Item{Hash=x.Hash,Name=x.Name}));
    Check(new EmojiStore(root).Items.Count==catalog.Items.Count,"real server catalog and image persistence");
}
Console.WriteLine($"Emoji resource verification: {checks} passed; artifacts: {root}");
