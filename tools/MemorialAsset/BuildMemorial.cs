using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEngine.Rendering;

public static class BuildMemorial {
 [Serializable] public class Part { public string name; public Vector3[] vertices; public Vector3[] normals; public Vector2[] uv; public int[] triangles; public bool face; }
 [Serializable] public class Geometry { public Part[] parts; public Vector3 expectedSize; }
 const string Folder="Assets/Memorial";
 static string Output { get { return Environment.GetEnvironmentVariable("MEMORIAL_OUTPUT"); } }
 static void Require(bool v,string msg) { if(!v) throw new Exception(msg); }
 public static void Build() {
  try {
   Directory.CreateDirectory(Folder); Directory.CreateDirectory(Folder+"/Meshes"); Directory.CreateDirectory(Folder+"/Materials");
   File.Copy(Path.Combine(Output,"MemorialFace.png"),Folder+"/MemorialFace.png",true);
   AssetDatabase.Refresh();
   var ti=(TextureImporter)AssetImporter.GetAtPath(Folder+"/MemorialFace.png"); ti.maxTextureSize=2048; ti.textureCompression=TextureImporterCompression.Uncompressed; ti.mipmapEnabled=true; ti.wrapMode=TextureWrapMode.Clamp; ti.sRGBTexture=true; ti.SaveAndReimport();
   var texture=AssetDatabase.LoadAssetAtPath<Texture2D>(Folder+"/MemorialFace.png");
   var face=new Material(Shader.Find("Unlit/Texture")); face.name="MemorialFace"; face.mainTexture=texture;
   var stone=new Material(Shader.Find("Standard"));stone.name="MemorialStone";stone.color=new Color(.78f,.80f,.81f);stone.SetFloat("_Glossiness",.15f);
   AssetDatabase.CreateAsset(face,Folder+"/Materials/MemorialFace.mat"); AssetDatabase.CreateAsset(stone,Folder+"/Materials/MemorialStone.mat");
   var geometry=JsonUtility.FromJson<Geometry>(File.ReadAllText(Path.Combine(Output,"geometry.json")));
   var root=new GameObject("Memorial");
   foreach(var part in geometry.parts) {
    var go=new GameObject(part.name);go.transform.SetParent(root.transform,false);
    var mesh=new Mesh {name=part.name};mesh.vertices=part.vertices;mesh.normals=part.normals;mesh.uv=part.uv;mesh.triangles=part.triangles;mesh.RecalculateBounds();
    AssetDatabase.CreateAsset(mesh,Folder+"/Meshes/"+part.name+".asset");
    go.AddComponent<MeshFilter>().sharedMesh=mesh;go.AddComponent<MeshRenderer>().sharedMaterial=part.face?face:stone;
    // Runtime owns optional collision; prefab remains collision-free.
   }
   PrefabUtility.SaveAsPrefabAsset(root,Folder+"/memorial.prefab"); UnityEngine.Object.DestroyImmediate(root); AssetDatabase.SaveAssets();
   var build=new AssetBundleBuild {assetBundleName="memorial.bundle",assetNames=new[]{Folder+"/memorial.prefab"}};
   var result=BuildPipeline.BuildAssetBundles(Output,new[]{build},BuildAssetBundleOptions.ChunkBasedCompression|BuildAssetBundleOptions.ForceRebuildAssetBundle,BuildTarget.StandaloneWindows64);
   Require(result!=null,"Bundle build failed");
   Debug.Log("MEMORIAL_BUILD_PASS "+Output); EditorApplication.Exit(0);
  } catch(Exception ex) {Debug.LogException(ex); EditorApplication.Exit(1);}
 }
 [Serializable] public class RendererEvidence {public string name;public int vertices;public int triangles;public string material;public string shader;public string texture;public int textureWidth;public int textureHeight;public Vector3 min;public Vector3 max;}
 [Serializable] public class Evidence {public string verdict;public string unityVersion;public string bundle;public string[] assets;public string prefab;public Vector3 min;public Vector3 max;public Vector3 size;public string axes;public float frontNormalDot;public RendererEvidence[] renderers;}
 public static void Render() {
  try {
   var bundle=AssetBundle.LoadFromFile(Path.Combine(Output,"memorial.bundle"));Require(bundle!=null,"Bundle null");
   var go=UnityEngine.Object.Instantiate(bundle.LoadAsset<GameObject>("assets/memorial/memorial.prefab"));
   RenderSettings.ambientMode=AmbientMode.Flat;RenderSettings.ambientLight=new Color(.45f,.45f,.45f);
   var light=new GameObject("MemorialVerifyLight").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.1f;light.transform.rotation=Quaternion.Euler(35,180,0);
   var cam=new GameObject("MemorialVerifyCamera").AddComponent<Camera>();cam.transform.position=new Vector3(0,.665f,4);cam.transform.LookAt(new Vector3(0,.665f,0));cam.orthographic=true;cam.orthographicSize=.95f;cam.backgroundColor=new Color(.22f,.24f,.27f);cam.clearFlags=CameraClearFlags.SolidColor;
   var rt=new RenderTexture(1200,1000,24);cam.targetTexture=rt;cam.Render();RenderTexture.active=rt;
   var image=new Texture2D(1200,1000,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,1200,1000),0,0);image.Apply();File.WriteAllBytes(Path.Combine(Output,"unity-preview.png"),image.EncodeToPNG());
   int photoPixels=0;for(int y=370;y<680;y++)for(int x=480;x<720;x++){var c=image.GetPixel(x,y);if(c.r>.55f&&c.g>.55f&&c.b>.55f)photoPixels++;}
   File.WriteAllText(Path.Combine(Output,"unity-render-evidence.json"),"{\"camera\":\"local +Z looking at origin\",\"brightPixelsInPhotoRegion\":"+photoPixels+",\"verdict\":\""+(photoPixels>1000?"pass":"fail")+"\"}");
   Require(photoPixels>1000,"Photo is not visible from local +Z");Debug.Log("MEMORIAL_RENDER_PASS "+photoPixels);EditorApplication.Exit(0);
  }catch(Exception ex){Debug.LogException(ex);EditorApplication.Exit(1);}
 }
 public static void Verify() {
  try {
   string path=Path.Combine(Output,"memorial.bundle"); var bundle=AssetBundle.LoadFromFile(path);Require(bundle!=null,"Bundle reopen returned null");
   var assets=bundle.GetAllAssetNames();Require(assets.Contains("assets/memorial/memorial.prefab"),"Required prefab address absent");
   var prefab=bundle.LoadAsset<GameObject>("assets/memorial/memorial.prefab");Require(prefab!=null,"Prefab null");var go=UnityEngine.Object.Instantiate(prefab);
   Require(go.GetComponentsInChildren<Collider>().Length==0,"Prefab must not contain colliders");
   var renderers=go.GetComponentsInChildren<MeshRenderer>();Require(renderers.Length==3,"Unexpected renderer count");
   Bounds bounds=new Bounds();bool first=true;var list=new System.Collections.Generic.List<RendererEvidence>();float frontDot=-1;
   foreach(var r in renderers) {
    var mesh=r.GetComponent<MeshFilter>().sharedMesh;var mat=r.sharedMaterial;Require(mesh!=null&&mesh.vertexCount>0&&mesh.triangles.Length>0,"Empty mesh");Require(mat!=null&&mat.shader!=null,"Empty material");
    if(first){bounds=r.bounds;first=false;}else bounds.Encapsulate(r.bounds);
    var t=mat.mainTexture;var e=new RendererEvidence{name=r.name,vertices=mesh.vertexCount,triangles=mesh.triangles.Length/3,material=mat.name,shader=mat.shader.name,texture=t?t.name:"",textureWidth=t?t.width:0,textureHeight=t?t.height:0,min=r.bounds.min,max=r.bounds.max};list.Add(e);
    if(r.name=="MemorialFace") {
     Require(mat.name=="MemorialFace","Face material name mismatch");Require(t!=null&&t.width>0&&t.height>0,"Face texture missing");
     // Unlit bundle optimization may strip unused vertex normals. Check actual triangle orientation.
     var vv=mesh.vertices;var tt=mesh.triangles;var uv=mesh.uv;frontDot=1;int texturedTriangles=0;
     for(int i=0;i<tt.Length;i+=3) {
      int a=tt[i],b=tt[i+1],c=tt[i+2];
      if((uv[a]-uv[b]).sqrMagnitude<.01f&&(uv[a]-uv[c]).sqrMagnitude<.01f)continue;
      texturedTriangles++;
      frontDot=Mathf.Min(frontDot,Vector3.Dot(Vector3.Cross(vv[b]-vv[a],vv[c]-vv[a]).normalized,Vector3.forward));
     }
     Require(texturedTriangles==2&&frontDot>.99f,"The two photo triangles must face local +Z");
     Require(r.bounds.center.z>0,"Face is on wrong side");
    }
   }
   Require(Mathf.Abs(bounds.min.y)<.001f,"Bottom not y=0"); Require((bounds.size-new Vector3(1.95f,1.33f,.65f)).magnitude<.004f,"Dimensions differ from specification");
   var ev=new Evidence{verdict="pass",unityVersion=Application.unityVersion,bundle=path,assets=assets,prefab="assets/memorial/memorial.prefab",min=bounds.min,max=bounds.max,size=bounds.size,axes="Width X; Up Y; Front +Z; local bottom Y=0",frontNormalDot=frontDot,renderers=list.ToArray()};
   File.WriteAllText(Path.Combine(Output,"unity-verification.json"),JsonUtility.ToJson(ev,true));
   Debug.Log("MEMORIAL_VERIFY_PASS "+JsonUtility.ToJson(ev));UnityEngine.Object.DestroyImmediate(go);bundle.Unload(true);EditorApplication.Exit(0);
  } catch(Exception ex) {Debug.LogException(ex);EditorApplication.Exit(1);}
 }
}
