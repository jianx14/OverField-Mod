using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEditor;
using UnityEditor.SceneManagement;
public static class GameCityValidation {
 [Serializable] class Result {public string verdict,scene,detail;public int renderers,missingMeshes,missingMaterials,unsupportedShaders,missingScripts,reusedInstances;public bool groundRaycast,roadRaycast;}
 public static void Run(){var r=new Result{scene="Assets/GameResourceCity/SakuraHarbor.unity",detail="Fresh Unity editor reopen; static references, shaders, mesh presence and downward raycasts. Visual rendering verified separately; gameplay/network and runtime AssetBundle not tested."};try{var s=EditorSceneManager.OpenScene(r.scene);var roots=s.GetRootGameObjects();var rs=roots.SelectMany(g=>g.GetComponentsInChildren<Renderer>(false)).ToArray();r.renderers=rs.Length;r.missingMeshes=roots.SelectMany(g=>g.GetComponentsInChildren<MeshFilter>(false)).Count(m=>!m.sharedMesh);r.missingMaterials=rs.Sum(x=>x.sharedMaterials.Count(m=>!m));r.unsupportedShaders=rs.Sum(x=>x.sharedMaterials.Count(m=>m&&(!m.shader||!m.shader.isSupported)));r.missingScripts=roots.SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).Sum(t=>GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject));r.reusedInstances=roots.SelectMany(g=>g.GetComponentsInChildren<Transform>(true)).Count(t=>t.name.StartsWith("Reuse_"));Physics.SyncTransforms();r.groundRaycast=Physics.Raycast(new Vector3(0,20,14),Vector3.down,30);r.roadRaycast=Physics.Raycast(new Vector3(32,20,0),Vector3.down,30);r.verdict=r.renderers>0&&r.missingMeshes==0&&r.missingMaterials==0&&r.unsupportedShaders==0&&r.missingScripts==0&&r.groundRaycast&&r.roadRaycast?"pass":"fail";}catch(Exception e){r.verdict="fail";r.detail=e.ToString();}File.WriteAllText(@"C:\Users\86156\Desktop\工具\mod\artifacts\game-resource-city\validation.json",JsonUtility.ToJson(r,true));Debug.Log("GAME_CITY_VALIDATION "+r.verdict);EditorApplication.Exit(r.verdict=="pass"?0:1);}
}
