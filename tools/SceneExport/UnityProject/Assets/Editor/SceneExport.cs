using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using Object=UnityEngine.Object;
public static class SceneExport {
 [Serializable] public class BundleEntry { public int id; public string path,name; }
 [Serializable] public class InputData { public int targetId; public BundleEntry[] bundles; public int[] missing; }
 [Serializable] public class Report {public string status,detail,unityVersion;public int bundlesLoaded,roots,renderers,meshes,vertices,missingScripts,externalReferences;public string scene;public bool playMode;public string[] inputs;}
 static string Root=>Directory.GetParent(Application.dataPath).FullName;
 static string Evidence=>Path.Combine(Root,"Evidence");
 static Report report;
 static Dictionary<Object,Object> clones=new Dictionary<Object,Object>();
 static int assetIndex;
 static void SaveReport(string name){Directory.CreateDirectory(Evidence);File.WriteAllText(Path.Combine(Evidence,name+".json"),JsonUtility.ToJson(report,true));Debug.Log("SCENE_EXPORT_REPORT "+JsonUtility.ToJson(report));}
 public static void Native(){
  report=new Report{status="started",unityVersion=Application.unityVersion};
  try{
   var input=JsonUtility.FromJson<InputData>(File.ReadAllText(Path.Combine(Evidence,"bundle-input.json")).TrimStart('\uFEFF'));
   if(input.missing.Length>0)throw new Exception("Missing dependencies: "+input.missing.Length);
   var bundles=new List<AssetBundle>();
   // Probe the scene container before allocating its complete dependency graph.
   var target=input.bundles.First(x=>x.id==input.targetId);
   var sceneBundle=AssetBundle.LoadFromFile(target.path);
   if(sceneBundle==null)throw new Exception("AssetBundle.LoadFromFile returned null for scene bundle "+target.path);
   bundles.Add(sceneBundle);report.bundlesLoaded++;
   foreach(var entry in input.bundles.Where(x=>x.id!=input.targetId)){
    var b=AssetBundle.LoadFromFile(entry.path);if(b==null)throw new Exception("Dependency rejected: "+entry.id+" "+entry.path);
    bundles.Add(b);report.bundlesLoaded++;
   }
   var paths=sceneBundle.GetAllScenePaths();if(paths.Length==0)throw new Exception("No scene paths in target bundle");
   Debug.Log("NATIVE_SCENE_PATH "+paths[0]);
   SceneManager.LoadScene(paths[0],LoadSceneMode.Single);
   var scene=SceneManager.GetActiveScene();
   if(!scene.isLoaded || scene.rootCount==0)throw new Exception("SceneManager.LoadScene did not yield a populated scene in Editor");
   MakeStandalone(scene);report.status="native-exported";SaveReport("native-result");EditorApplication.Exit(0);
  }catch(Exception e){report.status="native-blocked";report.detail=e.ToString();SaveReport("native-result");EditorApplication.Exit(2);}
 }
 public static void NativePlay(){
  SessionState.SetString("SceneExport.NativePlay","enter");EditorApplication.playModeStateChanged+=NativePlayState;EditorApplication.EnterPlaymode();
 }
 [InitializeOnLoadMethod]static void RestoreNativePlay(){if(!string.IsNullOrEmpty(SessionState.GetString("SceneExport.NativePlay","")))EditorApplication.playModeStateChanged+=NativePlayState;}
 static void NativePlayState(PlayModeStateChange state){
  string phase=SessionState.GetString("SceneExport.NativePlay","");
  if(state==PlayModeStateChange.EnteredPlayMode&&phase=="enter"){
   report=new Report{status="native-play-loading",unityVersion=Application.unityVersion};SessionState.SetString("SceneExport.NativePlay","loading");
   try{var input=JsonUtility.FromJson<InputData>(File.ReadAllText(Path.Combine(Evidence,"bundle-input.json")).TrimStart('\uFEFF'));AssetBundle target=null;
    foreach(var entry in input.bundles){var b=AssetBundle.LoadFromFile(entry.path);if(!b)throw new Exception("Dependency rejected: "+entry.id);report.bundlesLoaded++;if(entry.id==input.targetId)target=b;}
    if(!target)throw new Exception("Target missing");var paths=target.GetAllScenePaths();if(paths.Length==0)throw new Exception("No streamed scenes");
    SceneManager.sceneLoaded+=NativeSceneLoaded;SceneManager.LoadScene(paths[0],LoadSceneMode.Single);
   }catch(Exception e){NativePlayFail(e);}
  }
  if(state==PlayModeStateChange.EnteredEditMode&&phase=="exit"){
   SessionState.EraseString("SceneExport.NativePlay");report=JsonUtility.FromJson<Report>(SessionState.GetString("SceneExport.NativeReport",""));
   try{var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);var prefab=AssetDatabase.LoadAssetAtPath<GameObject>("Assets/ExtractedScene.prefab");if(!prefab)throw new Exception("Runtime extraction prefab missing");var root=(GameObject)PrefabUtility.InstantiatePrefab(prefab,scene);PrefabUtility.UnpackPrefabInstance(root,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);MakeStandalone(scene);report.status="native-play-exported";report.detail="Runtime scene hierarchy persisted via prefab; custom shaders replaced with Standard. Baked lighting/global scene settings require visual verification.";SaveReport("native-play-result");EditorApplication.Exit(0);}catch(Exception e){NativePlayFail(e);}
  }
 }
 static void NativeSceneLoaded(Scene scene,LoadSceneMode mode){
  SceneManager.sceneLoaded-=NativeSceneLoaded;
  try{Directory.CreateDirectory(Path.Combine(Application.dataPath,"Extracted"));AssetDatabase.Refresh();var roots=scene.GetRootGameObjects();
   // Source hierarchy is never persisted: unknown native script slots can survive removal.
   var container=RebuildCleanHierarchy(roots);
   AssetDatabase.SaveAssets();bool success;PrefabUtility.SaveAsPrefabAsset(container,"Assets/ExtractedScene.prefab",out success);if(!success)throw new Exception("Saving runtime extraction prefab failed");AssetDatabase.SaveAssets();
   SessionState.SetString("SceneExport.NativeReport",JsonUtility.ToJson(report));SessionState.SetString("SceneExport.NativePlay","exit");EditorApplication.ExitPlaymode();
  }catch(Exception e){NativePlayFail(e);}
 }
 static GameObject RebuildCleanHierarchy(GameObject[] roots){
  var container=new GameObject("Recovered Native Scene");var map=new Dictionary<Object,Object>();var pairs=new List<KeyValuePair<Component,Component>>();
  Action<Transform,Transform> create=null;create=(source,parent)=>{var go=new GameObject(source.name);go.layer=source.gameObject.layer;go.SetActive(false);go.transform.SetParent(parent,false);go.transform.localPosition=source.localPosition;go.transform.localRotation=source.localRotation;go.transform.localScale=source.localScale;map[source.gameObject]=go;map[source]=go.transform;foreach(Transform child in source)create(child,go.transform);};
  foreach(var root in roots)create(root.transform,container.transform);
  var allowed=new HashSet<Type>{typeof(MeshFilter),typeof(MeshRenderer),typeof(SkinnedMeshRenderer),typeof(MeshCollider),typeof(BoxCollider),typeof(SphereCollider),typeof(CapsuleCollider),typeof(Light),typeof(Terrain),typeof(TerrainCollider),typeof(LODGroup),typeof(ReflectionProbe)};
  foreach(var root in roots)foreach(var t in root.GetComponentsInChildren<Transform>(true))foreach(var source in t.GetComponents<Component>()){
   if(!source){report.missingScripts++;continue;}if(source is Transform)continue;if(!allowed.Contains(source.GetType())){report.missingScripts++;continue;}
   var target=((GameObject)map[t.gameObject]).AddComponent(source.GetType());EditorUtility.CopySerialized(source,target);map[source]=target;pairs.Add(new KeyValuePair<Component,Component>(source,target));
  }
  foreach(var pair in pairs){var so=new SerializedObject(pair.Value);var p=so.GetIterator();while(p.Next(true)){if(p.propertyType!=SerializedPropertyType.ObjectReference||p.propertyPath=="m_Script")continue;var value=p.objectReferenceValue;if(!value)continue;if(value is GameObject||value is Component){p.objectReferenceValue=map.TryGetValue(value,out var replacement)?replacement:null;}else p.objectReferenceValue=CloneAsset(value);}so.ApplyModifiedPropertiesWithoutUndo();}
  foreach(var root in roots)foreach(var t in root.GetComponentsInChildren<Transform>(true))((GameObject)map[t.gameObject]).SetActive(t.gameObject.activeSelf);
  return container;
 }
 static void NativePlayFail(Exception e){SessionState.EraseString("SceneExport.NativePlay");if(report==null)report=new Report();report.status="native-play-blocked";report.detail=e.ToString();SaveReport("native-play-result");EditorApplication.Exit(5);}
 static Object CloneAsset(Object source){
  if(source==null)return null;string assetPath=AssetDatabase.GetAssetPath(source);if(assetPath.StartsWith("Assets/",StringComparison.Ordinal)||assetPath.StartsWith("Packages/",StringComparison.Ordinal)||assetPath=="Resources/unity_builtin_extra"||assetPath=="Library/unity default resources")return source;if(clones.TryGetValue(source,out var existing))return existing;
  if(source is Shader)return Shader.Find("Standard");
  if(!(source is Mesh || source is Material || source is Texture || source is TerrainData || source is TerrainLayer || source.GetType().Name=="PhysicMaterial" || source.GetType().Name=="PhysicsMaterial" || source is AnimationClip || source is Avatar || source is AudioClip || source is Cubemap))throw new Exception("Unsupported transient asset: "+source.GetType()+" "+source.name);
  var clone=Object.Instantiate(source);clone.name=source.name;clones[source]=clone;
  string path="Assets/Extracted/"+(assetIndex++).ToString("D6")+"_"+new string(source.name.Select(c=>char.IsLetterOrDigit(c)?c:'_').Take(64).ToArray())+".asset";
  AssetDatabase.CreateAsset(clone,path);
  if(clone is Material mat){var shader=Shader.Find("Standard");if(shader)mat.shader=shader;}
  ReplaceReferences(clone);EditorUtility.SetDirty(clone);return clone;
 }
 static void ReplaceReferences(Object obj){
  var so=new SerializedObject(obj);var p=so.GetIterator();while(p.Next(true)){
   if(p.propertyType!=SerializedPropertyType.ObjectReference || p.propertyPath=="m_Script")continue;
   var value=p.objectReferenceValue;if(value==null || value is GameObject || value is Component)continue;
   p.objectReferenceValue=CloneAsset(value);
  }so.ApplyModifiedPropertiesWithoutUndo();
 }
 static void MakeStandalone(Scene scene){
  Directory.CreateDirectory(Path.Combine(Application.dataPath,"Extracted"));AssetDatabase.Refresh();
  foreach(var root in scene.GetRootGameObjects())foreach(var t in root.GetComponentsInChildren<Transform>(true)){
   report.missingScripts+=GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);GameObjectUtility.RemoveMonoBehavioursWithMissingScript(t.gameObject);
   foreach(var c in t.GetComponents<Component>())if(c!=null)ReplaceReferences(c);
  }
  if(RenderSettings.skybox)RenderSettings.skybox=(Material)CloneAsset(RenderSettings.skybox);
  if(RenderSettings.customReflectionTexture)RenderSettings.customReflectionTexture=(Texture)CloneAsset(RenderSettings.customReflectionTexture);
  var maps=LightmapSettings.lightmaps;foreach(var map in maps){if(map.lightmapColor)map.lightmapColor=(Texture2D)CloneAsset(map.lightmapColor);if(map.lightmapDir)map.lightmapDir=(Texture2D)CloneAsset(map.lightmapDir);if(map.shadowMask)map.shadowMask=(Texture2D)CloneAsset(map.shadowMask);}LightmapSettings.lightmaps=maps;
  AddCamera(scene);Directory.CreateDirectory(Path.Combine(Application.dataPath,"Scenes"));AssetDatabase.SaveAssets();
  report.scene="Assets/Scenes/ExportedScene.unity";if(!EditorSceneManager.SaveScene(scene,report.scene))throw new Exception("SaveScene failed");
  EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(report.scene,true)};
  CountScene(scene);
 }
 static void CountScene(Scene scene){var roots=scene.GetRootGameObjects();report.roots=roots.Length;report.renderers=roots.Sum(r=>r.GetComponentsInChildren<Renderer>(true).Length);var meshes=roots.SelectMany(r=>r.GetComponentsInChildren<MeshFilter>(true)).Select(x=>x.sharedMesh).Where(x=>x!=null).Distinct().ToArray();report.meshes=meshes.Length;report.vertices=meshes.Sum(x=>x.vertexCount);}
 static void AddCamera(Scene scene){
  foreach(var c in Object.FindObjectsOfType<Camera>())c.enabled=false;
  var rs=scene.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<Renderer>(true)).ToArray();var bounds=new Bounds(Vector3.zero,Vector3.one*10);if(rs.Length>0){bounds=rs[0].bounds;foreach(var r in rs)bounds.Encapsulate(r.bounds);}
  var go=new GameObject("Export Free Flight Camera");go.tag="MainCamera";var cam=go.AddComponent<Camera>();cam.nearClipPlane=.1f;cam.farClipPlane=Mathf.Max(2000,bounds.size.magnitude*3);go.AddComponent<AudioListener>();go.AddComponent<FreeFlyCamera>();
  go.transform.position=bounds.center+new Vector3(0,Mathf.Max(3,bounds.extents.y),-Mathf.Max(10,bounds.extents.z*1.5f));go.transform.LookAt(bounds.center);
  if(Object.FindObjectsOfType<Light>().Length==0){var light=new GameObject("Export Sun").AddComponent<Light>();light.type=LightType.Directional;light.transform.rotation=Quaternion.Euler(40,-30,0);}
  RenderSettings.ambientLight=new Color(.5f,.5f,.5f);
 }
 [MenuItem("Scene Export/Import FBX folder")]
 public static void ImportFbx(){
  report=new Report{status="started",unityVersion=Application.unityVersion};
  try{
   var args=Environment.GetCommandLineArgs();int i=Array.IndexOf(args,"-fbxSource");string source=i>=0?args[i+1]:Path.Combine(Root,"Incoming");
   var files=Directory.Exists(source)?Directory.GetFiles(source,"*.fbx",SearchOption.AllDirectories):new string[0];
   if(files.Length==0)throw new Exception("No FBX files found in "+source+". Supply -fbxSource <folder>. Preserve source transforms in FBX; one full-scene FBX is preferred.");
   string dest=Path.Combine(Application.dataPath,"Imported");Directory.CreateDirectory(dest);
   foreach(var file in Directory.GetFiles(source,"*",SearchOption.AllDirectories)){if(file.EndsWith(".dll",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".cs",StringComparison.OrdinalIgnoreCase)||file.EndsWith(".meta",StringComparison.OrdinalIgnoreCase))continue;var ext=Path.GetExtension(file).ToLowerInvariant();if(!new[]{".fbx",".png",".jpg",".jpeg",".tga",".tif",".tiff",".exr",".bmp"}.Contains(ext))continue;var relative=file.Substring(source.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar).Length).TrimStart(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar);string output=Path.Combine(dest,relative);Directory.CreateDirectory(Path.GetDirectoryName(output));File.Copy(file,output,true);}
   AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
   var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
   foreach(var guid in AssetDatabase.FindAssets("t:Model",new[]{"Assets/Imported"})){string path=AssetDatabase.GUIDToAssetPath(guid);if(!path.EndsWith(".fbx",StringComparison.OrdinalIgnoreCase))continue;var importer=(ModelImporter)AssetImporter.GetAtPath(path);importer.materialImportMode=ModelImporterMaterialImportMode.ImportStandard;importer.materialLocation=ModelImporterMaterialLocation.External;importer.SaveAndReimport();var model=AssetDatabase.LoadAssetAtPath<GameObject>(path);var instance=(GameObject)PrefabUtility.InstantiatePrefab(model,scene);PrefabUtility.UnpackPrefabInstance(instance,PrefabUnpackMode.Completely,InteractionMode.AutomatedAction);}
   report.inputs=files;MakeStandalone(scene);report.status="fbx-imported";SaveReport("fbx-result");if(Application.isBatchMode)EditorApplication.Exit(0);
  }catch(Exception e){report.status="fbx-blocked";report.detail=e.ToString();SaveReport("fbx-result");if(Application.isBatchMode)EditorApplication.Exit(3);else Debug.LogException(e);}
 }
 public static void CreateSmokeScene(){report=new Report{unityVersion=Application.unityVersion};var s=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);var cube=GameObject.CreatePrimitive(PrimitiveType.Cube);cube.name="Synthetic validation cube - not exported game content";MakeStandalone(s);report.status="synthetic-smoke-created";SaveReport("smoke-result");EditorApplication.Exit(0);}
 public static void Validate(){
  report=new Report{unityVersion=Application.unityVersion,status="validation-started"};
  try{var scene=EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity");report.scene=scene.path;CountScene(scene);if(report.renderers==0 || report.vertices==0)throw new Exception("No mesh geometry");
   var dependencies=AssetDatabase.GetDependencies(scene.path,true);report.inputs=dependencies;report.externalReferences=dependencies.Count(p=>!p.StartsWith("Assets/")&&!p.StartsWith("Packages/")&&!p.StartsWith("Resources/"));
   foreach(var root in scene.GetRootGameObjects())foreach(var t in root.GetComponentsInChildren<Transform>(true))report.missingScripts+=GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject);
   if(report.externalReferences>0)throw new Exception("Scene has non-project dependencies: "+string.Join(",",dependencies.Where(p=>!p.StartsWith("Assets/")&&!p.StartsWith("Packages/")&&!p.StartsWith("Resources/"))));
   foreach(var root in scene.GetRootGameObjects())foreach(var component in root.GetComponentsInChildren<Component>(true)){if(!component)continue;var so=new SerializedObject(component);var p=so.GetIterator();while(p.Next(true)){if(p.propertyType!=SerializedPropertyType.ObjectReference||p.objectReferenceValue==null||p.objectReferenceValue is Component||p.objectReferenceValue is GameObject)continue;var asset=AssetDatabase.GetAssetPath(p.objectReferenceValue);if(!(asset.StartsWith("Assets/")||asset.StartsWith("Packages/")||asset.StartsWith("Resources/")||asset=="Library/unity default resources"))throw new Exception("Non-project reference on "+component.name+" "+p.propertyPath+": "+asset);}}
   if(report.missingScripts>0)throw new Exception("Missing scripts remain");
   SessionState.SetString("SceneExport.Validation",JsonUtility.ToJson(report));EditorApplication.playModeStateChanged+=PlayState;EditorApplication.EnterPlaymode();
  }catch(Exception e){report.status="validation-failed";report.detail=e.ToString();SaveReport("validation-result");EditorApplication.Exit(4);}
 }
 [InitializeOnLoadMethod]static void RestoreValidation(){if(!string.IsNullOrEmpty(SessionState.GetString("SceneExport.Validation","")))EditorApplication.playModeStateChanged+=PlayState;}
 static void PlayState(PlayModeStateChange state){if(state!=PlayModeStateChange.EnteredPlayMode)return;report=JsonUtility.FromJson<Report>(SessionState.GetString("SceneExport.Validation",""));SessionState.EraseString("SceneExport.Validation");double until=EditorApplication.timeSinceStartup+3;EditorApplication.CallbackFunction tick=null;tick=()=>{if(EditorApplication.timeSinceStartup<until)return;EditorApplication.update-=tick;report.playMode=Application.isPlaying;CountScene(SceneManager.GetActiveScene());var camera=Camera.main;bool valid=report.playMode&&camera&&camera.GetComponent<FreeFlyCamera>()&&report.vertices>0;report.status=valid?"playmode-validated":"playmode-failed";report.detail="Observed Play Mode for three seconds; free-flight camera and mesh geometry checked.";SaveReport("validation-result");EditorApplication.Exit(valid?0:4);};EditorApplication.update+=tick;}
}
