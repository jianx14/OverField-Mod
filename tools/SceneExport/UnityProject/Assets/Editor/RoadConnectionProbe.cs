using System;using System.IO;using System.Linq;using UnityEngine;using UnityEditor;using UnityEditor.SceneManagement;
public static class RoadConnectionProbe{
 const string O=@"C:\Users\86156\Desktop\工具\mod\artifacts\expanded-city";
 [Serializable]class Rec{public string name,path;public Vector3 center,size;public string[] materials;public int vertices;}
 [Serializable]class Result{public Rec[] roads,context;}
 static Rec R(Renderer r){var p=r.transform;string path=p.name;while(p.parent){p=p.parent;path=p.name+"/"+path;}var mf=r.GetComponent<MeshFilter>();return new Rec{name=r.name,path=path,center=r.bounds.center*100,size=r.bounds.size*100,materials=r.sharedMaterials.Select(m=>m?m.name:"NULL").ToArray(),vertices=mf&&mf.sharedMesh?mf.sharedMesh.vertexCount:0};}
 static void Shot(Camera c,string n,Vector3 p,Vector3 aim,bool ortho=false){c.orthographic=ortho;c.orthographicSize=110;c.transform.position=p;c.transform.LookAt(aim);var rt=new RenderTexture(1600,1200,24);c.targetTexture=rt;c.Render();RenderTexture.active=rt;var t=new Texture2D(1600,1200,TextureFormat.RGB24,false);t.ReadPixels(new Rect(0,0,1600,1200),0,0);t.Apply();File.WriteAllBytes(O+"/"+n,t.EncodeToPNG());c.targetTexture=null;RenderTexture.active=null;UnityEngine.Object.DestroyImmediate(rt);UnityEngine.Object.DestroyImmediate(t);}
 public static void Run(){try{var s=EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity");var tt=s.GetRootGameObjects().SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).ToArray();var road=tt.First(t=>t.name=="主城_背景_道路");var r=new Result{roads=road.GetComponentsInChildren<Renderer>(true).Select(R).ToArray(),context=tt.Where(t=>new[]{"主城_后山","主城_广场地板","主城_咖啡店","主城_服装店","主城_家具店","主城_草地_a","主城_草地_b"}.Contains(t.name)).SelectMany(t=>t.GetComponentsInChildren<Renderer>(true)).Select(R).ToArray()};File.WriteAllText(O+"/road-probe.json",JsonUtility.ToJson(r,true));
 foreach(var root in s.GetRootGameObjects())root.transform.localScale*=100;
 foreach(var t in tt)if(t&&new[]{"LOD1","LOD2","LOD3"}.Contains(t.name))t.gameObject.SetActive(false);
 foreach(var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))UnityEngine.Object.DestroyImmediate(l.gameObject);
 var light=new GameObject("ProbeSun").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.05f;light.transform.rotation=Quaternion.Euler(50,-30,0);RenderSettings.fog=false;RenderSettings.ambientLight=new Color(.6f,.6f,.6f);
 var cam=new GameObject("ProbeCamera").AddComponent<Camera>();cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=new Color(.6f,.78f,.86f);cam.farClipPlane=2000;cam.nearClipPlane=.2f;
  Shot(cam,"original-top.png",new Vector3(10,250,-15),new Vector3(10,0,-15),true);Shot(cam,"original-context.png",new Vector3(100,90,-130),new Vector3(0,0,0));
  Shot(cam,"original-shop-block-top.png",new Vector3(-9,250,-150),new Vector3(-9,0,-150),true);
  Shot(cam,"original-shop-block.png",new Vector3(-57,23,-108),new Vector3(-27,7,-152));
  File.WriteAllText(O+"/local-renderers.json",JsonUtility.ToJson(new Result { context=tt.Where(t=>t&&t.gameObject.activeInHierarchy).Select(t=>t.GetComponent<Renderer>()).Where(q=>q&&q.bounds.max.z>-210&&q.bounds.min.z<-90&&q.bounds.max.x>-100&&q.bounds.min.x<65).Select(R).Select(q=>{q.center/=100;q.size/=100;return q;}).ToArray()},true));
  Debug.Log("ROAD_PROBE_DONE");EditorApplication.Exit(0);
 }catch(Exception e){Debug.LogException(e);EditorApplication.Exit(2);}}
}
