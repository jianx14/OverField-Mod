using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering;
public static class GameCityBuilder {
 const string Dest="Assets/GameResourceCity";
 static string Output=@"C:\Users\86156\Desktop\工具\mod\artifacts\game-resource-city";
 static Transform[] sources;static GameObject city;static int serial;
 static Dictionary<string,Material> mats=new Dictionary<string,Material>();
 [Serializable] class Item {public string source,name;public Vector3 position,size;}
 [Serializable] class Manifest {public string units="Unity metre; original export normalized by measured bounds",status;public List<Item> reused=new List<Item>();public int renderers,triangles,missingMaterials,colliders;}
 static Manifest manifest;
 static Material Mat(string n,Color c){if(mats.ContainsKey(n))return mats[n];var m=new Material(Shader.Find("Standard"));m.name=n;m.color=c;m.SetFloat("_Glossiness",.12f);AssetDatabase.CreateAsset(m,Dest+"/Materials/"+n+".mat");mats[n]=m;return m;}
 static GameObject Box(string n,Vector3 p,Vector3 s,Material m){var g=GameObject.CreatePrimitive(PrimitiveType.Cube);g.name=n;g.transform.SetParent(city.transform);g.transform.position=p;g.transform.localScale=s;g.GetComponent<Renderer>().sharedMaterial=m;return g;}
 static Bounds B(GameObject g){var rs=g.GetComponentsInChildren<Renderer>(false).Where(r=>r.enabled).ToArray();if(rs.Length==0)throw new Exception("Empty "+g.name);var b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);return b;}
 static GameObject Place(string name,float x,float z,float height,float yaw=0,float floor=.18f){
 var src=sources.FirstOrDefault(t=>t.name==name);if(!src)throw new Exception("Missing source "+name);
 var wrap=new GameObject("Reuse_"+name+"_"+(serial++));wrap.transform.SetParent(city.transform);
 var g=UnityEngine.Object.Instantiate(src.gameObject);g.transform.SetParent(wrap.transform,true);g.SetActive(true);
 foreach(var t in g.GetComponentsInChildren<Transform>(true)){if(t.name=="LOD1"||t.name=="LOD2"||t.name=="LOD3"||t.name.Contains("ShadowsOnly"))t.gameObject.SetActive(false);}
 foreach(var l in g.GetComponentsInChildren<LODGroup>(true))UnityEngine.Object.DestroyImmediate(l);
 var b=B(g);g.transform.localScale*=height/b.size.y;b=B(g);g.transform.position-=new Vector3(b.center.x,b.min.y,b.center.z);wrap.transform.rotation=Quaternion.Euler(0,yaw,0);wrap.transform.position=new Vector3(x,floor,z);
 foreach(var mf in g.GetComponentsInChildren<MeshFilter>(false))if(mf.sharedMesh&&height>6&&!name.Contains("树")){var mc=mf.gameObject.AddComponent<MeshCollider>();mc.sharedMesh=mf.sharedMesh;}
 manifest.reused.Add(new Item{source=name,name=wrap.name,position=wrap.transform.position,size=B(wrap).size});return wrap;
 }
 static void Pink(GameObject g){Foliage(g,true);}
 static void Foliage(GameObject g,bool pink){foreach(var r in g.GetComponentsInChildren<Renderer>(false)){var slots=r.sharedMaterials;for(int i=0;i<slots.Length;i++){var s=slots[i];if(!s||!s.mainTexture)continue;string key=(pink?"Sakura_":"Leaves_")+s.GetInstanceID();if(!mats.ContainsKey(key)){var m=new Material(s);m.name=key;m.shader=Shader.Find("Standard");m.color=Color.white;m.SetFloat("_Glossiness",0);m.SetFloat("_Mode",1);m.SetFloat("_Cutoff",.4f);m.SetInt("_SrcBlend",1);m.SetInt("_DstBlend",0);m.SetInt("_ZWrite",1);m.EnableKeyword("_ALPHATEST_ON");m.renderQueue=2450;
 if(pink){var tex=s.mainTexture;var rt=RenderTexture.GetTemporary(tex.width,tex.height,0);Graphics.Blit(tex,rt);RenderTexture.active=rt;var copy=new Texture2D(tex.width,tex.height,TextureFormat.RGBA32,false);copy.ReadPixels(new Rect(0,0,tex.width,tex.height),0,0);var px=copy.GetPixels();for(int k=0;k<px.Length;k++){var c=px[k];if(c.g>c.r*.88f&&c.g>c.b*1.08f){float v=Mathf.Clamp01(c.grayscale*1.4f+.25f);px[k]=new Color(v,v*.53f,v*.72f,c.a);}}copy.SetPixels(px);copy.Apply();string p=Dest+"/Materials/"+key+".png";File.WriteAllBytes(p,copy.EncodeToPNG());RenderTexture.active=null;RenderTexture.ReleaseTemporary(rt);UnityEngine.Object.DestroyImmediate(copy);AssetDatabase.ImportAsset(p);m.mainTexture=AssetDatabase.LoadAssetAtPath<Texture2D>(p);}
 AssetDatabase.CreateAsset(m,Dest+"/Materials/"+key+".mat");mats[key]=m;}slots[i]=mats[key];}r.sharedMaterials=slots;}}
 static void Compact(){Directory.CreateDirectory(Dest+"/Meshes");var meshes=new Dictionary<Mesh,Mesh>();foreach(var t in city.GetComponentsInChildren<Transform>(true).Reverse().ToArray())if(t!=city.transform&&!t.gameObject.activeInHierarchy)UnityEngine.Object.DestroyImmediate(t.gameObject);foreach(var mf in city.GetComponentsInChildren<MeshFilter>()){var src=mf.sharedMesh;if(!src||AssetDatabase.GetAssetPath(src).StartsWith(Dest))continue;if(!meshes.ContainsKey(src)){var clone=UnityEngine.Object.Instantiate(src);AssetDatabase.CreateAsset(clone,Dest+"/Meshes/mesh_"+meshes.Count+".asset");meshes[src]=clone;}mf.sharedMesh=meshes[src];var mc=mf.GetComponent<MeshCollider>();if(mc)mc.sharedMesh=mf.sharedMesh;}}

 public static void Build(){try{
 Directory.CreateDirectory(Output);Directory.CreateDirectory(Dest+"/Materials");mats.Clear();manifest=new Manifest();serial=0;
 var original=EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity");sources=original.GetRootGameObjects().SelectMany(r=>r.GetComponentsInChildren<Transform>(true)).ToArray();
 city=new GameObject("GameResourceCity_SakuraHarbor");
 var pavement=Mat("PaleStone",new Color(.43f,.45f,.43f));var asphalt=Mat("Asphalt",new Color(.115f,.14f,.16f));var white=Mat("RoadWhite",new Color(.93f,.91f,.79f));var yellow=Mat("RoadYellow",new Color(.95f,.71f,.22f));var grass=Mat("Grass",new Color(.37f,.55f,.28f));var sea=Mat("Sea",new Color(.16f,.57f,.68f));var dark=Mat("Metal",new Color(.13f,.2f,.22f));
 Box("DistrictFoundation",new Vector3(0,-.55f,14),new Vector3(116,1,112),pavement);
 Box("SeafrontRoad",new Vector3(32,.02f,14),new Vector3(10,.12f,112),asphalt);Box("CrossStreet",new Vector3(-10,.025f,-23),new Vector3(96,.12f,10),asphalt);
 foreach(float x in new[]{27.5f,36.5f})Box("RoadEdge",new Vector3(x,.1f,14),new Vector3(.12f,.02f,112),white);
 foreach(float z in new[]{-27.5f,-18.5f})Box("RoadEdge",new Vector3(-10,.11f,z),new Vector3(96,.02f,.12f),white);
 for(int z=-37;z<68;z+=7)Box("LaneDash",new Vector3(32,.105f,z),new Vector3(.14f,.02f,3),yellow);
 for(int x=-55;x<25;x+=7)Box("LaneDash",new Vector3(x,.11f,-23),new Vector3(3,.02f,.14f),yellow);
 for(int i=0;i<8;i++){Box("ZebraEast",new Vector3(28+i,.12f,-10),new Vector3(.5f,.02f,3),white);Box("ZebraSouth",new Vector3(16,.12f,-27+i),new Vector3(3,.02f,.5f),white);}
 Box("Promenade",new Vector3(46,.12f,14),new Vector3(16,.24f,112),pavement);
 Box("Water",new Vector3(175,-1,14),new Vector3(242,.1f,430),sea);
 Place("主城_咖啡店",-32,-3,13,0);Place("主城_服装店",-10,-3,12,0);Place("主城_家具店",12,-3,12,0);
 Place("主城_杂货铺",-31,26,13,0);Place("主城_烧烤店",-8,26,9,0);Place("Home_Buding_Villa_b",13,27,14,0);
 Place("主城_罗塔大楼",-25,63,26,0);Place("Home_Buding_Villa_c",13,58,19,0);
 var tree=sources.FirstOrDefault(t=>t.parent&&t.parent.name.Contains("植物")&&t.GetComponentsInChildren<Renderer>(true).Any(r=>r.sharedMaterials.Any(m=>m&&m.name.Contains("Cherry"))))??sources.First(t=>t.name=="主城_大树_a_2");
 File.WriteAllText(Path.Combine(Output,"tree-source.txt"),tree.name);
 for(int i=0;i<8;i++){float z=-32+i*13;Box("TreeBed",new Vector3(46,.28f,z),new Vector3(7,.3f,8),grass);var t=Place(tree.name,46,z,8.4f+(i%3)*.7f,i*37,.45f);Pink(t);Place("主城_长椅_a_可坐",41,z+3,1.05f,90);Place("主城_垃圾桶_a",40,z-3,1.1f);}
 foreach(float x in new[]{-47f,-21f,4f,23f})foreach(float z in new[]{-14f,15f,43f}){Place("主城_大树_a_2",x,z,6.4f,0);Place("主城_木花盆_02",x+2,z, .7f,0);}
 for(int i=0;i<27;i++)Place("主城_广场围墙护栏_01",53,-38+i*4,1.1f,0);
 for(int i=0;i<13;i++){float z=-36+i*8;Box("LampPole",new Vector3(38,2.8f,z),new Vector3(.13f,5.6f,.13f),dark);Box("LampArm",new Vector3(37.6f,5.5f,z),new Vector3(.9f,.13f,.13f),dark);Box("LampLantern",new Vector3(37.2f,5.25f,z),new Vector3(.36f,.5f,.36f),white);}
 foreach(var t in city.transform.Cast<Transform>().Where(t=>t.name.Contains("大树")).ToArray())Foliage(t.gameObject,false);
 var grout=Mat("PavingGrout",new Color(.37f,.39f,.39f));for(int x=-56;x<27;x+=3)Box("PavingJoint",new Vector3(x,-.038f,14),new Vector3(.025f,.012f,110),grout);for(int z=-40;z<70;z+=3)Box("PavingJoint",new Vector3(-15,-.037f,z),new Vector3(84,.012f,.025f),grout);
 for(int i=0;i<8;i++){float z=-32+i*13;Place("主城_木花盆_02",43,z-3,.7f,90,.25f);}
 Compact();
 var scene=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Additive);UnityEngine.SceneManagement.SceneManager.MoveGameObjectToScene(city,scene);EditorSceneManager.CloseScene(original,true);
 RenderSettings.ambientMode=AmbientMode.Trilight;RenderSettings.ambientSkyColor=new Color(.72f,.82f,.89f);RenderSettings.ambientEquatorColor=new Color(.58f,.62f,.64f);RenderSettings.ambientGroundColor=new Color(.38f,.4f,.38f);RenderSettings.fog=true;RenderSettings.fogColor=new Color(.64f,.8f,.86f);RenderSettings.fogMode=FogMode.Linear;RenderSettings.fogStartDistance=160;RenderSettings.fogEndDistance=420;
 var sun=new GameObject("Sun").AddComponent<Light>();sun.type=LightType.Directional;sun.intensity=1.25f;sun.transform.rotation=Quaternion.Euler(46,-35,0);sun.shadows=LightShadows.Soft;QualitySettings.shadowDistance=180;
 var cam=new GameObject("Main Camera").AddComponent<Camera>();cam.tag="MainCamera";cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.64f,.8f,.86f);cam.farClipPlane=600;cam.nearClipPlane=.1f;cam.fieldOfView=48;cam.transform.position=new Vector3(105,90,-117);cam.transform.LookAt(new Vector3(-3,4,14));cam.gameObject.AddComponent<FreeFlyCamera>();
 EditorSceneManager.SaveScene(scene,Dest+"/SakuraHarbor.unity");PrefabUtility.SaveAsPrefabAsset(city,Dest+"/SakuraHarbor.prefab");AssetDatabase.SaveAssets();
 var rs=city.GetComponentsInChildren<Renderer>(false);manifest.renderers=rs.Length;manifest.colliders=city.GetComponentsInChildren<Collider>(false).Length;manifest.missingMaterials=rs.Sum(r=>r.sharedMaterials.Count(m=>!m));manifest.triangles=city.GetComponentsInChildren<MeshFilter>(false).Where(m=>m.sharedMesh).Sum(m=>m.sharedMesh.triangles.Length/3);manifest.status="assembled-static-scene";File.WriteAllText(Path.Combine(Output,"manifest.json"),JsonUtility.ToJson(manifest,true));
 Render(cam,"overview.png",new Vector3(95,80,-107),new Vector3(-5,4,14));Render(cam,"street.png",new Vector3(24,17,-36),new Vector3(-14,6,7));Render(cam,"waterfront.png",new Vector3(66,25,-37),new Vector3(40,5,23));
 AssetDatabase.ExportPackage(new[]{Dest},Path.Combine(Output,"SakuraHarbor.unitypackage"),ExportPackageOptions.Recurse|ExportPackageOptions.IncludeDependencies);
 Debug.Log("GAME_CITY_DONE "+manifest.renderers+" renderers, "+manifest.reused.Count+" reused instances");EditorApplication.Exit(0);
 }catch(Exception e){Debug.LogException(e);EditorApplication.Exit(2);}}
 static void Render(Camera c,string name,Vector3 p,Vector3 target){c.transform.position=p;c.transform.LookAt(target);var rt=new RenderTexture(1600,1000,24);rt.antiAliasing=4;c.targetTexture=rt;c.Render();RenderTexture.active=rt;var t=new Texture2D(1600,1000,TextureFormat.RGB24,false);t.ReadPixels(new Rect(0,0,1600,1000),0,0);t.Apply();File.WriteAllBytes(Path.Combine(Output,name),t.EncodeToPNG());c.targetTexture=null;RenderTexture.active=null;UnityEngine.Object.DestroyImmediate(t);UnityEngine.Object.DestroyImmediate(rt);}
}
