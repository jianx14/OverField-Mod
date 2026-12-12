using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
public static class NewCity {
 static string Out = @"C:\Users\86156\Desktop\工具\mod\artifacts\city-game-assets";
 [Serializable] public class Node {public string path,name; public Vector3 size,center;public int renderers;}
 [Serializable] public class Inventory { public List<Node> nodes=new List<Node>(); }
 public static void Inspect(){try{
 Directory.CreateDirectory(Out);var scene=EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity");var inv=new Inventory();
 foreach(var root in scene.GetRootGameObjects()) foreach(var t in root.GetComponentsInChildren<Transform>(true)){
 if(t.childCount==0)continue;var rs=t.GetComponentsInChildren<Renderer>(true);if(rs.Length==0)continue;
 var b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);
 inv.nodes.Add(new Node{path=PathOf(t),name=t.name,size=b.size,center=b.center,renderers=rs.Length});}
 File.WriteAllText(Path.Combine(Out,"hierarchy.json"),JsonUtility.ToJson(inv,true));Debug.Log("CITY_INSPECT nodes="+inv.nodes.Count);EditorApplication.Exit(0);
 }catch(Exception e){Debug.LogException(e);EditorApplication.Exit(1);}}
 static string PathOf(Transform t){return t.parent?PathOf(t.parent)+"/"+t.name:t.name;}
}
