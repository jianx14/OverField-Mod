using System.Text.Json;
using AssetStudio;
var root=Path.GetFullPath(args[0]);
var rows=JsonSerializer.Deserialize<JsonElement[]>(File.ReadAllText(Path.Combine(root,"model-map.json")));
var json=new JsonSerializerOptions{WriteIndented=true,IncludeFields=true};
int limit=args.Length>1?int.Parse(args[1]):int.MaxValue;
int shard=args.Length>2?int.Parse(args[2]):0, shards=args.Length>3?int.Parse(args[3]):1;
string resultName=shards>1?$"results-shard{shard}.json":"results.json";
var results=new List<object>();
foreach(var row in rows.Where((r,i)=>i%shards==shard).Take(limit)){
 string name=row.GetProperty("name").GetString(); var manager=new AssetsManager();
 try{
 if(row.GetProperty("path").ValueKind==JsonValueKind.Null){results.Add(new{name,status="missing"});continue;}
 string[] files=new[]{row.GetProperty("path").GetString()}.Concat(row.GetProperty("dependencies").EnumerateArray().Select(p=>p.GetString())).Distinct().ToArray();
 var stdout=Console.Out;try{Console.SetOut(TextWriter.Null);manager.LoadFiles(files);}finally{Console.SetOut(stdout);}
 var primary=manager.assetsFileList.First();
 var roots=primary.Objects.OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)).ToArray();
 // Prefab bundles can contain no geometry: follow dependencies to actual imported model roots.
 bool followed=!roots.Any(g=>HasGeometry(g.m_Transform));
 if(followed)roots=manager.assetsFileList.Skip(1).SelectMany(f=>f.Objects).OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)&&HasGeometry(g.m_Transform)).ToArray();
 int exported=0;
 foreach(var go in roots){
 if(!HasGeometry(go.m_Transform))continue;
 string safe=string.Join("_",go.m_Name.Split(Path.GetInvalidFileNameChars()));
 string dir=Path.Combine(root,"models",name,safe);Directory.CreateDirectory(dir);
 try{
 if(File.Exists(Path.Combine(dir,"model-info.json"))){results.Add(JsonSerializer.Deserialize<JsonElement>(File.ReadAllText(Path.Combine(dir,"model-info.json"))));exported++;continue;}
 File.WriteAllText(Path.Combine(dir,"source-rig.json"),JsonSerializer.Serialize(new {sourceAssignedBones=AssignedBones(go.m_Transform),sourceHierarchy=SourceFrame(go.m_Transform)},json));
 var converted=new ModelConverter(go,ImageFormat.Png,Array.Empty<AnimationClip>());var meshes=converted.MeshList;
 if(meshes.Count==0||meshes.Sum(m=>m.VertexList.Count)==0)throw new Exception("No converted geometry");
 long weighted=0;int invalidWeights=0,invalidBones=0;
 foreach(var mesh in meshes)foreach(var v in mesh.VertexList){
 if(v.Weights==null)continue;if(v.Weights.Any(w=>w>0))weighted++;
 float sum=v.Weights.Sum();if(sum>0&&Math.Abs(sum-1)>0.02)invalidWeights++;
 for(int i=0;i<v.Weights.Length;i++)if(v.Weights[i]>0&&(v.BoneIndices==null||i>=v.BoneIndices.Length||v.BoneIndices[i]<0||v.BoneIndices[i]>=(mesh.BoneList?.Count??0)))invalidBones++;
 }
 int sourceAssignedBones=AssignedBones(go.m_Transform);bool sourceUnboundRigid=invalidBones>0&&sourceAssignedBones==0;
 if(sourceUnboundRigid){foreach(var m in meshes)foreach(var v in m.VertexList){v.Weights=null;v.BoneIndices=null;}weighted=0;invalidBones=0;invalidWeights=0;}
 if(invalidBones>0||invalidWeights>0)throw new Exception($"Invalid skinning: bones={invalidBones}, weights={invalidWeights}");
 string fbx=Path.Combine(dir,safe+".fbx");
 ModelExporter.ExportFbx(fbx,converted,false,0.25f,true,weighted>0,false,true,false,1f,false,1f,3,false);
 if(!File.Exists(fbx)||new FileInfo(fbx).Length<1000)throw new Exception("Absent/empty FBX");
 File.WriteAllText(Path.Combine(dir,"skeleton.json"),JsonSerializer.Serialize(Frame(converted.RootFrame),json));
 var stats=new{name,gameObject=go.m_Name,status="ok",dependencyRoot=followed,sourceAssignedBones,sourceUnboundRigid,sourceFile=go.assetsFile.fileName,skinning=weighted>0?"skinned":"rigid",file=Path.GetRelativePath(root,fbx).Replace('\\','/'),meshes=meshes.Count,vertices=meshes.Sum(m=>m.VertexList.Count),triangles=meshes.Sum(m=>m.SubmeshList.Sum(s=>s.FaceList.Count)),boneBindings=meshes.Sum(m=>m.BoneList?.Count??0),uniqueBones=meshes.SelectMany(m=>m.BoneList??new()).Select(b=>b.Path).Distinct().Count(),weightedVertices=weighted,invalidWeights,invalidBones,textures=converted.TextureList.Count,materials=converted.MaterialList.Count,morphs=converted.MorphList.Count,bytes=new FileInfo(fbx).Length};
 File.WriteAllText(Path.Combine(dir,"model-info.json"),JsonSerializer.Serialize(stats,json));results.Add(stats);exported++;Console.WriteLine($"OK {name}/{safe} vertices={stats.vertices} bones={stats.uniqueBones} textures={stats.textures}");
 }catch(Exception ex){results.Add(new{name,gameObject=go.m_Name,status="failed",error=ex.ToString()});Console.WriteLine($"FAILED {name}/{go.m_Name}: {ex.Message}");}
 }
 if(exported==0)results.Add(new{name,status="empty",roots=roots.Select(g=>g.m_Name).ToArray()});
 }catch(Exception ex){results.Add(new{name,status="failed",error=ex.ToString()});Console.WriteLine($"FAILED {name}: {ex.Message}");}
 finally{manager.Clear();GC.Collect();File.WriteAllText(Path.Combine(root,resultName),JsonSerializer.Serialize(results,json));}
}
static object SourceFrame(Transform t){t.m_GameObject.TryGet(out var g);return new{name=g?.m_Name,assignedBones=g?.m_SkinnedMeshRenderer?.m_Bones.Count(p=>p.TryGet(out var _))??0,children=t.m_Children.Select(p=>p.TryGet(out var c)?SourceFrame(c):null).ToArray()};}
static int AssignedBones(Transform t){int n=0;if(t.m_GameObject.TryGet(out var g)&&g.m_SkinnedMeshRenderer!=null)n+=g.m_SkinnedMeshRenderer.m_Bones.Count(p=>p.TryGet(out var _));foreach(var c in t.m_Children)if(c.TryGet(out var child))n+=AssignedBones(child);return n;}
static bool HasGeometry(Transform t){if(t.m_GameObject.TryGet(out var g)&&(g.m_SkinnedMeshRenderer!=null||g.m_MeshRenderer!=null||g.m_MeshFilter!=null))return true;foreach(var c in t.m_Children)if(c.TryGet(out var child)&&HasGeometry(child))return true;return false;}
static object Frame(ImportedFrame f)=>new{name=f.Name,path=f.Path,position=f.LocalPosition,rotationEuler=f.LocalRotation,scale=f.LocalScale,children=Enumerable.Range(0,f.Count).Select(i=>Frame(f[i])).ToArray()};
