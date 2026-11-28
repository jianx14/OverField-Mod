using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
public static class ScenePreview {
 [Serializable]class View {public string image;public Vector3 position,target;public float coverage;}
 [Serializable]class Report {public string status,detail;public int activeRenderers;public Bounds centralBounds;public View[] views;}
 public static void Render(){
  var dir=Path.Combine(Directory.GetParent(Application.dataPath).FullName,"Evidence");Directory.CreateDirectory(dir);var report=new Report();
  try{
   var scene=EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity");var main=ScenePolish.MainRoot(scene);if(!main)throw new Exception("Main-scene root missing");var rs=main.GetComponentsInChildren<Renderer>(false).Where(r=>r.enabled&&r.bounds.size.sqrMagnitude>0&&r.bounds.size.magnitude<5000).ToArray();report.activeRenderers=rs.Length;
   if(rs.Length==0)throw new Exception("No active renderers to preview");
   // Robust central range prevents remote helper objects and map islands from dominating framing.
   var xs=rs.Select(r=>r.bounds.center.x).OrderBy(v=>v).ToArray();var ys=rs.Select(r=>r.bounds.center.y).OrderBy(v=>v).ToArray();var zs=rs.Select(r=>r.bounds.center.z).OrderBy(v=>v).ToArray();int lo=(int)(rs.Length*.1f),hi=Math.Min(rs.Length-1,(int)(rs.Length*.9f));
   var bounds=ScenePolish.MainBounds(scene);report.centralBounds=bounds;
   var camera=Camera.main;if(!camera)camera=new GameObject("Preview Camera").AddComponent<Camera>();camera.enabled=true;camera.clearFlags=CameraClearFlags.SolidColor;camera.backgroundColor=new Color(.09f,.12f,.16f);camera.nearClipPlane=.3f;camera.farClipPlane=Mathf.Max(4000,bounds.size.magnitude*5);camera.fieldOfView=55;
   float radius=Mathf.Max(20,Mathf.Max(bounds.extents.x,bounds.extents.z));var center=bounds.center;var views=new System.Collections.Generic.List<View>();
   Vector3[] positions={center+new Vector3(0,radius*.8f,-radius*1.8f),center+new Vector3(radius*1.4f,radius*.9f,-radius*1.4f),center+new Vector3(0,radius*.2f,-radius*.55f)};
   for(int i=0;i<positions.Length;i++){
    camera.transform.position=positions[i];camera.transform.LookAt(center);var rt=new RenderTexture(1280,720,24,RenderTextureFormat.ARGB32);rt.Create();camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;var image=new Texture2D(1280,720,TextureFormat.RGB24,false);image.ReadPixels(new Rect(0,0,1280,720),0,0);image.Apply();string filename=i==0?"scene-preview.png":"scene-preview-"+(i+1)+".png";File.WriteAllBytes(Path.Combine(dir,filename),image.EncodeToPNG());var pixels=image.GetPixels32();var bg=pixels[0];int foreground=pixels.Count(p=>Math.Abs(p.r-bg.r)+Math.Abs(p.g-bg.g)+Math.Abs(p.b-bg.b)>24);views.Add(new View{image=filename,position=positions[i],target=center,coverage=(float)foreground/pixels.Length});RenderTexture.active=null;camera.targetTexture=null;UnityEngine.Object.DestroyImmediate(image);UnityEngine.Object.DestroyImmediate(rt);
   }
   report.views=views.ToArray();report.status="rendered";report.detail="Coverage is RGB difference from upper-left pixel, an approximate non-background metric; preview cameras are temporary and the saved scene is unchanged.";File.WriteAllText(Path.Combine(dir,"preview-result.json"),JsonUtility.ToJson(report,true));Debug.Log("SCENE_PREVIEW "+JsonUtility.ToJson(report));EditorApplication.Exit(0);
  }catch(Exception e){report.status="render-failed";report.detail=e.ToString();File.WriteAllText(Path.Combine(dir,"preview-result.json"),JsonUtility.ToJson(report,true));Debug.LogException(e);EditorApplication.Exit(6);}
 }
}
