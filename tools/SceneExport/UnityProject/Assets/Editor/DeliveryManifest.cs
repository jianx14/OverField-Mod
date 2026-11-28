using System;
using System.IO;
using UnityEngine;
using UnityEditor;
public static class DeliveryManifest {
 [Serializable]class Manifest{public string scene;public string[] dependencies;}
 public static void Run(){var manifest=new Manifest{scene="Assets/Scenes/ExportedScene.unity"};manifest.dependencies=AssetDatabase.GetDependencies(manifest.scene,true);string evidence=Path.Combine(Directory.GetParent(Application.dataPath).FullName,"Evidence");Directory.CreateDirectory(evidence);File.WriteAllText(Path.Combine(evidence,"delivery-dependencies.json"),JsonUtility.ToJson(manifest,true));Debug.Log("DELIVERY_DEPENDENCIES "+manifest.dependencies.Length);if(Application.isBatchMode)EditorApplication.Exit(0);}
}
