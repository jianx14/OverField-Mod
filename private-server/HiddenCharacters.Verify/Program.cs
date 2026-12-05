using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using OverField.PrivateServer;

if (args.Length != 1) throw new ArgumentException("Provide read-only installed gameRoot.");
string game = Path.GetFullPath(args[0]);
const string prefix = "PackageManifest_DefaultPackage";
const string build = "2026-10-21-14-05-50", baseVersion = "2026-11-25-19-54-41";
int passed = 0;
void Check(bool condition, string label) { if (!condition) throw new Exception("FAIL " + label); Console.WriteLine("PASS " + label); passed++; }
string Md5(byte[] bytes) => Convert.ToHexString(MD5.HashData(bytes)).ToLowerInvariant();
string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
var pack = OFSFHiddenCharacters.For(build, baseVersion) ?? throw new Exception("Missing restoration pack");
Check(OFSFHiddenCharacters.For(build, pack.Version) == pack, "loader accepts its exact private version for restart");
Check(OFSFHiddenCharacters.For(build, "5018-08-04-01-01-07") == null && OFSFHiddenCharacters.For("2026-10-21-14-06-13", pack.Version) == null, "loader rejects other private versions and channels");
string cache = Path.Combine(game,"launcher_Data/yoo/DefaultPackage");
string streaming = Path.Combine(game,"launcher_Data/StreamingAssets/yoo/DefaultPackage");
string activeFile = Path.Combine(cache,"ManifestFiles",prefix+".version");
byte[] activeBefore = File.ReadAllBytes(activeFile);
string originalConfig = Path.Combine(cache,"CacheFiles",pack.BaseConfigMd5[..2],pack.BaseConfigMd5,"__data");
string configBefore = Sha(File.ReadAllBytes(originalConfig));
byte[] baseManifest = pack.Baseline[prefix+"_"+baseVersion+".bytes"];
var entries = Regex.Matches(Encoding.Latin1.GetString(baseManifest), @"\.bundle[\s\S]{4}\x20\x00([a-f0-9]{32})\x08\x00[a-f0-9]{8}([\s\S]{8})").Select(m => (Digest:m.Groups[1].Value, Size:BitConverter.ToInt64(Encoding.Latin1.GetBytes(m.Groups[2].Value)))).ToArray();
var sample = entries.Where(e => e.Digest != pack.BaseConfigMd5).OrderBy(e => e.Size).First();
string InstalledPath(string digest) { string p=Path.Combine(cache,"CacheFiles",digest[..2],digest,"__data"); return File.Exists(p)?p:Path.Combine(streaming,digest+".bundle"); }
byte[] originalSample = File.ReadAllBytes(InstalledPath(sample.Digest));
Check(Md5(originalSample)==sample.Digest,"representative installed original bundle MD5");
var fixture = Path.Combine(AppContext.BaseDirectory,"restart-fixture-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(fixture);
try
{
    using (var real = new OFSFDispatch(game,22102))
    {
        real.Start();
        Check(real.RestoredCharacterResources && real.BundleCount==8944 && real.MissingBundleCount==0,"real installation mounts restored resources without missing bundles");
        await Probe(real,"real",true);
    }
    // Emulate YooAsset having discarded the base patch manifest and old config cache.
    // Other original bundles are sparse size-only placeholders, never advertised as verified content.
    string fm=Path.Combine(fixture,"launcher_Data/yoo/DefaultPackage/ManifestFiles");
    string fs=Path.Combine(fixture,"launcher_Data/StreamingAssets/yoo/DefaultPackage");
    Directory.CreateDirectory(fm);Directory.CreateDirectory(fs);
    File.WriteAllText(Path.Combine(fixture,"version"),build);
    File.WriteAllText(Path.Combine(fm,prefix+".version"),pack.Version);
    foreach(string extension in new[]{".bytes",".hash"}) File.Copy(Path.Combine(streaming,prefix+"_"+build+extension),Path.Combine(fs,prefix+"_"+build+extension));
    foreach(var entry in entries)
    {
        if(entry.Digest==pack.BaseConfigMd5)continue;
        string dest=Path.Combine(fs,entry.Digest+".bundle");
        if(entry.Digest==sample.Digest)File.WriteAllBytes(dest,originalSample);
        else
        {
            using var file=new FileStream(dest,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read);
            if(!Sparse.DeviceIoControl(file.SafeFileHandle,0x900C4,IntPtr.Zero,0,IntPtr.Zero,0,out _,IntPtr.Zero)) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
            file.SetLength(entry.Size);
        }
    }
    Check(!File.Exists(Path.Combine(fm,prefix+"_"+baseVersion+".bytes")) && !File.Exists(Path.Combine(fs,pack.BaseConfigMd5+".bundle")),"restart fixture has no original patch manifest or config file");
    using(var restart = new OFSFDispatch(fixture,22102))
    {
        restart.Start();
        Check(restart.RestoredCharacterResources && restart.BundleCount==8944 && restart.MissingBundleCount==0,"private-version second startup mounts using embedded baseline");
        await Probe(restart,"restart",false);
    }
    Check(File.ReadAllText(Path.Combine(fm,prefix+".version"))==pack.Version && !File.Exists(Path.Combine(fm,prefix+"_"+baseVersion+".bytes")),"restart uses in-memory baseline without rewriting fixture resources");
    Check(File.ReadAllBytes(activeFile).SequenceEqual(activeBefore) && Sha(File.ReadAllBytes(originalConfig))==configBefore && File.ReadAllBytes(InstalledPath(sample.Digest)).SequenceEqual(originalSample),"installed version/config/original bundle remain unchanged");
    Console.WriteLine($"ALL {passed} CHECKS PASSED; version={pack.Version}; realBundles=8944; restartBaseline=verified; sparse placeholders never requested as valid original bytes");
}
finally
{
    // This absolute path was created above solely for this test. Never clean the gameRoot.
    if(Path.GetFullPath(fixture).StartsWith(Path.GetFullPath(AppContext.BaseDirectory),StringComparison.OrdinalIgnoreCase) && Path.GetFileName(fixture).StartsWith("restart-fixture-",StringComparison.Ordinal)) Directory.Delete(fixture,true);
}

async Task Probe(OFSFDispatch dispatch,string label,bool allPublic)
{
    Check(dispatch.CurrentVersion==build+"_"+pack.Version,label+" currentVersion is restored build_privateVersion");
    using var http=new HttpClient{BaseAddress=new Uri(dispatch.BaseUrl),Timeout=TimeSpan.FromSeconds(30)};
    foreach(string route in new[]{"region_info","client_hot_update"})
    {
        using var doc=JsonDocument.Parse(await http.GetStringAsync("/dispatch/"+route));
        Check(doc.RootElement.GetProperty("currentVersion").GetString()==dispatch.CurrentVersion,label+" dispatch "+route+" version");
    }
    string resources="/Resources/"+build+"/";
    var list=allPublic?pack.Public:pack.Public.Where(x=>!x.Key.EndsWith(".bundle") || x.Key==pack.Public.Keys.First(k=>k.EndsWith(".bundle"))).ToDictionary(x=>x.Key,x=>x.Value);
    foreach(var item in list)
    {
        byte[] response=await http.GetByteArrayAsync(resources+item.Key);
        Check(response.SequenceEqual(item.Value),label+" exact GET "+item.Key);
    }
    foreach(var item in pack.Baseline)
        Check((await http.GetByteArrayAsync(resources+item.Key)).SequenceEqual(item.Value),label+" baseline fallback GET "+item.Key);
    byte[] manifest=await http.GetByteArrayAsync(resources+prefix+"_"+pack.Version+".bytes");
    Check(await http.GetStringAsync(resources+prefix+"_"+pack.Version+".hash")==Md5(manifest),label+" served manifest MD5 hash");
    Check((await http.GetByteArrayAsync(resources+sample.Digest+".bundle")).SequenceEqual(originalSample),label+" original bundle exact unchanged GET");
    const string configName="3c7e2449c6e6f977ba80673eeebe9a75.bundle";
    foreach(string name in new[]{configName,pack.Public.Keys.First(k=>k.EndsWith(".bundle")&&k!=configName),sample.Digest+".bundle"})
    {
        byte[] expected=pack.Public.TryGetValue(name,out var content)?content:originalSample;
        using(var response=await http.SendAsync(new HttpRequestMessage(HttpMethod.Head,resources+name)))
            Check(response.StatusCode==HttpStatusCode.OK && response.Content.Headers.ContentLength==expected.Length && (await response.Content.ReadAsByteArrayAsync()).Length==0,label+" HEAD "+name);
        using var request=new HttpRequestMessage(HttpMethod.Get,resources+name);
        request.Headers.Range=new System.Net.Http.Headers.RangeHeaderValue(7,22);
        using var range=await http.SendAsync(request);
        Check(range.StatusCode==HttpStatusCode.PartialContent && (await range.Content.ReadAsByteArrayAsync()).SequenceEqual(expected.Skip(7).Take(16)) && range.Content.Headers.ContentRange?.From==7 && range.Content.Headers.ContentRange?.To==22,label+" Range "+name);
    }
}
static class Sparse
{
    [DllImport("kernel32.dll",SetLastError=true)]
    internal static extern bool DeviceIoControl(SafeFileHandle handle,uint code,IntPtr input,uint inputSize,IntPtr output,uint outputSize,out uint returned,IntPtr overlapped);
}
