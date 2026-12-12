using System.Text.Json;
using AssetStudio;
var root=Path.GetFullPath(args[0]);
var exportRoot=args.FirstOrDefault(a=>a.StartsWith("--export-root="))?.Substring(14)??root;
var rows=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(root,"model-map.json")));
bool retry=args.Contains("--retry-failed");
var previous=retry?JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(root,"results.json"))):Array.Empty<JsonElement>();
var failures=previous.Where(r=>r.GetProperty("status").GetString()=="failed"&&r.TryGetProperty("gameObject",out _)).Select(r=>r.GetProperty("name").GetString()+"|"+r.GetProperty("gameObject").GetString()).ToHashSet();
var results=new List<object>(previous.Where(r=>r.GetProperty("status").GetString()!="failed").Cast<object>());var json=new JsonSerializerOptions{WriteIndented=true,IncludeFields=true};
foreach(var row in rows){
 string name=row.GetProperty("name").GetString();
 if(retry&&!failures.Any(k=>k.StartsWith(name+"|")))continue;
 if(row.GetProperty("path").ValueKind==JsonValueKind.Null){results.Add(new{name,status="missing"});continue;}
 var manager=new AssetsManager();
 try{
 var files=new[]{row.GetProperty("path").GetString()}.Concat(row.GetProperty("dependencies").EnumerateArray().Select(p=>p.GetString())).Distinct().ToArray();
 var stdout=Console.Out;try{Console.SetOut(TextWriter.Null);manager.LoadFiles(files);}finally{Console.SetOut(stdout);}
 var primary=manager.assetsFileList.First();
 var roots=primary.Objects.OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)).ToArray();
 var candidates=roots.Where(g=>HasRenderer(g.m_Transform)).ToArray();
 bool fallback=candidates.Length==0;
 if(fallback&&row.GetProperty("assets").EnumerateArray().Any(a=>a.GetString().EndsWith(".prefab",StringComparison.OrdinalIgnoreCase)&&a.GetString().Contains("furniture",StringComparison.OrdinalIgnoreCase)))candidates=manager.assetsFileList.SelectMany(f=>f.Objects).OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)&&HasRenderer(g.m_Transform)).ToArray();
 int exported=0;int index=0;
 foreach(var go in candidates){
 string safe=string.Join("_",go.m_Name.Split(Path.GetInvalidFileNameChars()));string dir=Path.Combine(exportRoot,"models",name,$"{index++:D3}_{safe}");Directory.CreateDirectory(dir);
 if(retry&&!failures.Contains(name+"|"+go.m_Name))continue;
 try{
 File.WriteAllText(Path.Combine(dir,"source-hierarchy.json"),JsonSerializer.Serialize(SourceFrame(go.m_Transform),json));
 var converted=new ModelConverter(go,ImageFormat.Png,Array.Empty<AnimationClip>());var meshes=converted.MeshList;
 File.WriteAllText(Path.Combine(dir,"skeleton.json"),JsonSerializer.Serialize(Frame(converted.RootFrame),json));
 if(meshes.Count==0){
 var report=RendererInfo(go.m_Transform).ToArray();File.WriteAllText(Path.Combine(dir,"renderer-diagnostics.json"),JsonSerializer.Serialize(report,json));
 if(report.Any(r=>r.resolvedMesh))throw new Exception("Renderer has source geometry but converter produced none");
 results.Add(new{name,gameObject=go.m_Name,status="no_source_geometry",renderers=report});continue;
 }
 bool sourceHasSkin=HasSkin(go.m_Transform);long unusedRigidWeights=0;
 var rigs=SkinRenderers(go.m_Transform).ToArray();
 File.WriteAllText(Path.Combine(dir,"source-rig.json"),JsonSerializer.Serialize(rigs.Select(s=>new{assignedBones=s.m_Bones.Length,resolvedBones=s.m_Bones.Count(b=>b.TryGet(out var _))}),json));
 if(!sourceHasSkin||rigs.All(s=>s.m_Bones.Length==0))foreach(var mesh in meshes)foreach(var v in mesh.VertexList)if(v.Weights!=null){if(v.Weights.Any(w=>w>0))unusedRigidWeights++;v.Weights=null;v.BoneIndices=null;}
 long weighted=0;int invalidWeights=0,invalidBones=0;
 foreach(var mesh in meshes)foreach(var v in mesh.VertexList){if(v.Weights==null)continue;if(v.Weights.Any(w=>w>0))weighted++;float sum=v.Weights.Sum();if(sum>0&&Math.Abs(sum-1)>0.02)invalidWeights++;for(int i=0;i<v.Weights.Length;i++)if(v.Weights[i]>0&&(v.BoneIndices==null||i>=v.BoneIndices.Length||v.BoneIndices[i]<0||v.BoneIndices[i]>=(mesh.BoneList?.Count??0)))invalidBones++;}
 if(invalidWeights>0||invalidBones>0)throw new Exception($"Invalid weights: sums={invalidWeights} indices={invalidBones} sourceHasSkin={sourceHasSkin} bindings={meshes.Sum(m=>m.BoneList?.Count??0)}");
 string fbx=Path.Combine(dir,safe+".fbx");ModelExporter.ExportFbx(fbx,converted,false,0.25f,true,weighted>0,false,true,false,1f,false,1f,3,false);
 if(!File.Exists(fbx)||new FileInfo(fbx).Length<1000)throw new Exception("FBX absent or empty");
 File.WriteAllText(Path.Combine(dir,"skeleton.json"),JsonSerializer.Serialize(Frame(converted.RootFrame),json));
 var stats=new{name,gameObject=go.m_Name,status="ok",dependencyGeometryFallback=fallback,sourceHasSkin,unusedRigidWeights,sourceSerializedFile=go.assetsFile.fileName,skinning=weighted>0?"skinned":"rigid",file=Path.GetRelativePath(exportRoot,fbx).Replace('\\','/'),meshes=meshes.Count,vertices=meshes.Sum(m=>m.VertexList.Count),triangles=meshes.Sum(m=>m.SubmeshList.Sum(s=>s.FaceList.Count)),boneBindings=meshes.Sum(m=>m.BoneList?.Count??0),weightedVertices=weighted,invalidWeights,invalidBones,textures=converted.TextureList.Count,materials=converted.MaterialList.Count,bytes=new FileInfo(fbx).Length};
 File.WriteAllText(Path.Combine(dir,"model-info.json"),JsonSerializer.Serialize(stats,json));results.Add(stats);exported++;Console.WriteLine($"OK {name}/{safe}: {stats.vertices} vertices weighted={weighted} textures={stats.textures} fallback={fallback}");
 }catch(Exception ex){results.Add(new{name,gameObject=go.m_Name,status="failed",error=ex.ToString()});Console.WriteLine($"FAILED {name}/{safe}: {ex.Message}");}
 }
 if(exported==0)results.Add(new{name,status="empty",primaryRoots=roots.Select(g=>g.m_Name).ToArray(),types=primary.Objects.GroupBy(o=>o.GetType().Name).ToDictionary(g=>g.Key,g=>g.Count())});
 }catch(Exception ex){results.Add(new{name,status="failed",error=ex.ToString()});Console.WriteLine($"FAILED {name}: {ex.Message}");}finally{manager.Clear();GC.Collect();}
 File.WriteAllText(Path.Combine(root,"results.json"),JsonSerializer.Serialize(results,json));
}
static IEnumerable<(string renderer,string gameObject,bool resolvedMesh)> RendererInfo(Transform t){
 if(t.m_GameObject.TryGet(out var g)){
 if(g.m_SkinnedMeshRenderer!=null)yield return ("SkinnedMeshRenderer",g.m_Name,g.m_SkinnedMeshRenderer.m_Mesh.TryGet(out var _));
 if(g.m_MeshRenderer!=null)yield return ("MeshRenderer",g.m_Name,g.m_MeshFilter!=null&&g.m_MeshFilter.m_Mesh.TryGet(out var _));
 }foreach(var c in t.m_Children)if(c.TryGet(out var child))foreach(var r in RendererInfo(child))yield return r;
}
static IEnumerable<SkinnedMeshRenderer> SkinRenderers(Transform t){if(t.m_GameObject.TryGet(out var g)&&g.m_SkinnedMeshRenderer!=null)yield return g.m_SkinnedMeshRenderer;foreach(var c in t.m_Children)if(c.TryGet(out var child))foreach(var s in SkinRenderers(child))yield return s;}
static bool HasSkin(Transform t){if(t.m_GameObject.TryGet(out var g)&&g.m_SkinnedMeshRenderer!=null)return true;foreach(var c in t.m_Children)if(c.TryGet(out var child)&&HasSkin(child))return true;return false;}
static bool HasRenderer(Transform t){if(t.m_GameObject.TryGet(out var g)&&(g.m_SkinnedMeshRenderer!=null||g.m_MeshRenderer!=null))return true;foreach(var c in t.m_Children)if(c.TryGet(out var child)&&HasRenderer(child))return true;return false;}
static object SourceFrame(Transform t)=>new{name=t.m_GameObject.TryGet(out var g)?g.m_Name:"",position=t.m_LocalPosition,rotationQuaternion=t.m_LocalRotation,scale=t.m_LocalScale,children=t.m_Children.Where(p=>p.TryGet(out var _)).Select(p=>{p.TryGet(out var c);return SourceFrame(c);}).ToArray()};
static object Frame(ImportedFrame f)=>new{name=f.Name,path=f.Path,position=f.LocalPosition,rotationEuler=f.LocalRotation,scale=f.LocalScale,children=Enumerable.Range(0,f.Count).Select(i=>Frame(f[i])).ToArray()};
