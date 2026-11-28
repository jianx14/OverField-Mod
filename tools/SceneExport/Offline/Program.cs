using System.Text.Json;
using AssetStudio;
var root=Path.GetFullPath(args[0]);
using var map=JsonDocument.Parse(File.ReadAllText(Path.Combine(root,"scene-map.json")));
var paths=map.RootElement.GetProperty("bundles").EnumerateArray().Select(b=>b.GetProperty("path").GetString()).Where(p=>p!=null).ToArray();
var manager=new AssetsManager();manager.LoadFiles(paths);
var objects=manager.assetsFileList.SelectMany(f=>f.Objects).ToArray();
var roots=objects.OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)).ToArray();
var report=new {sources=manager.assetsFileList.Select(f=>new{f.fileName,f.originalPath,roots=f.Objects.OfType<GameObject>().Count(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _))}).ToArray(),files=manager.assetsFileList.Count,versions=manager.assetsFileList.Select(f=>f.unityVersion).Distinct().ToArray(),types=objects.GroupBy(o=>o.GetType().Name).ToDictionary(g=>g.Key,g=>g.Count()),roots=roots.Select(g=>new{name=g.m_Name,pathId=g.m_PathID,children=g.m_Transform.m_Children.Length}).ToArray()};
File.WriteAllText(Path.Combine(root,"offline-inspect.json"),JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true}));
Console.WriteLine($"INSPECT files={report.files} roots={roots.Length} meshes={objects.OfType<Mesh>().Count()}");
if(args.Contains("--export")){
 var dir=Path.Combine(root,"FBX");Directory.CreateDirectory(dir);var results=new List<object>();
 int targetId=map.RootElement.GetProperty("scene").GetProperty("bundle_id").GetInt32();
 string targetPath=map.RootElement.GetProperty("bundles").EnumerateArray().First(b=>b.GetProperty("id").GetInt32()==targetId).GetProperty("path").GetString();
 var sceneRoots=manager.assetsFileList.Where(f=>!f.fileName.EndsWith(".sharedAssets",StringComparison.OrdinalIgnoreCase)&&string.Equals(Path.GetFullPath(f.originalPath??""),Path.GetFullPath(targetPath),StringComparison.OrdinalIgnoreCase)).SelectMany(f=>f.Objects).OfType<GameObject>().Where(g=>g.m_Transform!=null&&!g.m_Transform.m_Father.TryGet(out var _)).ToArray();
 if(sceneRoots.Length==0)throw new Exception("No roots found in source scene container; refusing to export dependency prefabs as a scene.");
 Console.WriteLine($"Exporting {sceneRoots.Length} scene roots only");
 foreach(var g in sceneRoots){
  try{var model=new ModelConverter(g,ImageFormat.Png,Array.Empty<AnimationClip>());if(model.MeshList.Count==0)continue;
   var safe=string.Join("_",g.m_Name.Split(Path.GetInvalidFileNameChars()));var file=Path.Combine(dir,$"{g.m_PathID}_{safe}.fbx");
   ModelExporter.ExportFbx(file,model,false,0.25f,true,false,false,true,false,1f,false,1f,3,false);
   results.Add(new{name=g.m_Name,file,rootPosition=model.RootFrame.LocalPosition,rootRotation=model.RootFrame.LocalRotation,rootScale=model.RootFrame.LocalScale,meshes=model.MeshList.Count,textures=model.TextureList.Count,materials=model.MaterialList.Count});
  }catch(Exception e){results.Add(new{name=g.m_Name,error=e.ToString()});}
 }
 File.WriteAllText(Path.Combine(root,"fbx-results.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions{WriteIndented=true}));
}
