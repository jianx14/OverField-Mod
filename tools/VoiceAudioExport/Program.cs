using AssetStudio;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

var root=Path.GetFullPath(args[0]);
int shard=int.Parse(args[1]), shards=int.Parse(args[2]), limit=args.Length>3?int.Parse(args[3]):int.MaxValue;
NativeLibrary.SetDllImportResolver(typeof(FMOD.System).Assembly,(name,asm,paths)=>name.Contains("fmod",StringComparison.OrdinalIgnoreCase)?NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory,"x64","fmod.dll")):IntPtr.Zero);
var opts=new JsonSerializerOptions{WriteIndented=true};
var rows=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(root,"disk-map.json")))!;
var resultPath=Path.Combine(root,$"results-{shard:D2}.json");
var results=File.Exists(resultPath)?JsonNode.Parse(File.ReadAllText(resultPath))!.AsArray():new JsonArray();
var completed=results.OfType<JsonObject>().Where(x=>x["record_type"]?.ToString()=="bundle_complete" && x["clipsFailed"]!.GetValue<int>()==0 && x["mappedAssets"]!.GetValue<int>()==x["expectedAssets"]!.GetValue<int>()).Select(x=>x["index"]!.GetValue<int>()).ToHashSet();
void Add(object o)=>results.Add(JsonSerializer.SerializeToNode(o));
void Save(){var temp=resultPath+".tmp";File.WriteAllText(temp,results.ToJsonString(opts));File.Move(temp,resultPath,true);}
string Safe(string s){var v=string.Join("_",s.Split(Path.GetInvalidFileNameChars()));return v.TrimEnd(' ','.');}
foreach(var row in rows.Where(r=>r.GetProperty("index").GetInt32()%shards==shard).Take(limit)) {
 int index=row.GetProperty("index").GetInt32(); if(completed.Contains(index)){Console.WriteLine($"RESUME {index}");continue;}
 for(int ri=results.Count-1;ri>=0;ri--)if(results[ri]?["index"]?.GetValue<int>()==index && results[ri]?["status"]?.ToString()!="ok")results.RemoveAt(ri);
 string bundle=row.GetProperty("bundle").GetString()!;
 var manager=new AssetsManager();int clipsOk=0,clipsFailed=0,mapped=0;var expected=row.GetProperty("assets").EnumerateArray().ToArray();
 try {
  var stdout=Console.Out;try{Console.SetOut(TextWriter.Null);manager.LoadFiles(new[]{row.GetProperty("path").GetString()!});}finally{Console.SetOut(stdout);}
  var clips=manager.assetsFileList.SelectMany(f=>f.Objects).OfType<AudioClip>().ToArray();
  var map=new Dictionary<string,AudioClip>(StringComparer.OrdinalIgnoreCase);var nulls=new List<string>();
  foreach(var ab in manager.assetsFileList.SelectMany(f=>f.Objects).OfType<AssetBundle>())foreach(var kv in ab.m_Container){
   if(kv.Value.asset.TryGet(out AssetStudio.Object obj)&&obj is AudioClip ac){if(map.TryGetValue(kv.Key,out var prior)&&prior!=ac)throw new Exception("Duplicate container path points to distinct clips: "+kv.Key);map[kv.Key]=ac;}else nulls.Add(kv.Key);
  }
  var paths=clips.ToDictionary(c=>c,c=>new List<string>());
  foreach(var a in expected){string ap=a.GetProperty("asset_path").GetString()!;if(map.TryGetValue(ap,out var c)){paths[c].Add(ap);mapped++;}else Add(new{record_type="asset",index,bundle,asset_path=ap,asset_id=a.GetProperty("id").GetInt32(),status="failed",error=nulls.Contains(ap,StringComparer.OrdinalIgnoreCase)?"container_null_or_non_audio":"asset_path_not_in_container"});}
  foreach(var c in clips){
   var assetPaths=paths[c];if(assetPaths.Count==0)assetPaths.AddRange(map.Where(kv=>kv.Value==c).Select(kv=>kv.Key));
   if(assetPaths.Count==0)assetPaths.Add($"Assets/ResBundle/Voice/UNKNOWN/{bundle}/{c.m_Name}.orphan");
   foreach(var ap in assetPaths)try{
    var priorResult=results.OfType<JsonObject>().FirstOrDefault(r=>r["record_type"]?.ToString()=="clip" && r["index"]?.GetValue<int>()==index && r["asset_path"]?.ToString()==ap && r["status"]?.ToString()=="ok");
    if(priorResult!=null && File.Exists(Path.Combine(root,priorResult["file"]!.ToString()))){clipsOk++;continue;}
    var lang=ap.Split('/').FirstOrDefault(x=>x.Equals("CN",StringComparison.OrdinalIgnoreCase)||x.Equals("JPN",StringComparison.OrdinalIgnoreCase))?.ToUpperInvariant()??"UNKNOWN";
    var segments=ap.Replace('\\','/').Split('/');var start=Array.FindIndex(segments,s=>s.Equals(lang,StringComparison.OrdinalIgnoreCase));
    var relSegments=(start>=0?segments.Skip(start+1):segments.AsEnumerable()).Select(Safe).ToArray();
    if(relSegments.Any(s=>s.Length==0||s==".."))throw new Exception("Unsafe output path");
    var relative=Path.Combine(new[]{"audio",lang}.Concat(relSegments).ToArray());relative=Path.ChangeExtension(relative,".wav");
    var full=Path.GetFullPath(Path.Combine(root,relative)); if(!full.StartsWith(Path.Combine(root,"audio")+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))throw new Exception("Output escaped audio root");
    bool collision=File.Exists(full);if(collision){relative=Path.Combine(Path.GetDirectoryName(relative)!,Path.GetFileNameWithoutExtension(relative)+$"__b{index}_p{c.m_PathID}.wav");full=Path.Combine(root,relative);if(File.Exists(full))throw new Exception("Disambiguated output exists; refusing overwrite");}
    var data=new AudioClipConverter(c).ConvertToWav();if(data==null||data.Length<44)throw new Exception("Decoder returned empty WAV");
    using var br=new BinaryReader(new MemoryStream(data));if(new string(br.ReadChars(4))!="RIFF")throw new Exception("Missing RIFF");var riff=br.ReadUInt32();if(riff+8!=data.Length)throw new Exception("RIFF size mismatch");if(new string(br.ReadChars(4))!="WAVE")throw new Exception("Missing WAVE");
    int rate=0,channels=0,bits=0,format=0,offset=0,size=0,align=0,byteRate=0;
    while(br.BaseStream.Position+8<=data.Length){var tag=new string(br.ReadChars(4));var len=br.ReadInt32();long end=br.BaseStream.Position+len;if(len<0||end>data.Length)throw new Exception("Invalid chunk bounds");if(tag=="fmt "){format=br.ReadUInt16();channels=br.ReadUInt16();rate=br.ReadInt32();byteRate=br.ReadInt32();align=br.ReadUInt16();bits=br.ReadUInt16();}if(tag=="data"){offset=(int)br.BaseStream.Position;size=len;}br.BaseStream.Position=end+(len&1);}
    if(format!=1||bits!=16||channels<=0||rate<=0||size<=0||align!=channels*2||byteRate!=rate*align||size%align!=0)throw new Exception($"Unexpected PCM {format}/{bits}/{rate}/{channels}");
    int peak=0;long nonzero=0;for(int p=offset;p<offset+size;p+=2){int v=BitConverter.ToInt16(data,p);peak=Math.Max(peak,Math.Abs(v));if(v!=0)nonzero++;}
    double seconds=(double)size/byteRate,durationDelta=seconds-c.m_Length;bool durationOk=Math.Abs(durationDelta)<=Math.Max(.1,c.m_Length*.005);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);using(var fs=new FileStream(full,FileMode.CreateNew,FileAccess.Write))fs.Write(data);
    Add(new{record_type="clip",index,bundle,pathID=c.m_PathID,asset_path=ap,name=c.m_Name,language=lang,file=relative.Replace('\\','/'),seconds,rate,channels,bits,peak,nonzero,silent=nonzero==0,sourceCompression=c.m_CompressionFormat.ToString(),sourceFormat=c.m_Format,sourceType=c.m_Type.ToString(),sourceBytes=c.m_Size,sourceSeconds=c.m_Length,durationDelta,durationOk,bytes=data.Length,collision,status=durationOk?"ok":"duration_mismatch"});clipsOk++;
   }catch(Exception ex){clipsFailed++;Add(new{record_type="clip",index,bundle,pathID=c.m_PathID,asset_path=ap,name=c.m_Name,sourceCompression=c.m_CompressionFormat.ToString(),status="failed",error=ex.ToString()});}
  }
  Add(new{record_type="bundle_complete",index,bundle,expectedAssets=expected.Length,mappedAssets=mapped,clipObjects=clips.Length,clipsOk,clipsFailed,nullContainerPaths=nulls,status="complete"});
 }catch(Exception ex){Add(new{record_type="bundle_failed",index,bundle,status="failed",error=ex.ToString()});}
 finally{manager.Clear();GC.Collect();Save();Console.WriteLine($"BUNDLE {index} mapped={mapped}/{expected.Length} exported={clipsOk} failed={clipsFailed}");}
}
Console.WriteLine($"DONE shard={shard} results={resultPath}");
