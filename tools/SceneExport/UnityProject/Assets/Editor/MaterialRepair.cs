using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEditor;
public static class MaterialRepair {
 [Serializable]class Report {public string status;public int materials,baseMaps,baseColors,clearedReferences;}
 static SerializedProperty Saved(Material material,string collection,string key){var so=new SerializedObject(material);var array=so.FindProperty("m_SavedProperties."+collection);if(array==null)return null;for(int i=0;i<array.arraySize;i++){var item=array.GetArrayElementAtIndex(i);if(item.FindPropertyRelative("first").stringValue==key)return item.FindPropertyRelative("second");}return null;}
 static bool ProjectTexture(Texture texture){if(!texture)return false;string path=AssetDatabase.GetAssetPath(texture);if(path=="Resources/unity_builtin_extra"||path=="Library/unity default resources")return true;return (path.StartsWith("Assets/")||path.StartsWith("Packages/"))&&!string.IsNullOrEmpty(AssetDatabase.AssetPathToGUID(path));}
 public static void Run(){
  var report=new Report{status="materials-repaired"};
  foreach(var guid in AssetDatabase.FindAssets("t:Material",new[]{"Assets"})){
   string path=AssetDatabase.GUIDToAssetPath(guid);if(path.StartsWith("Assets/Extracted/")||!path.EndsWith(".mat",StringComparison.OrdinalIgnoreCase))continue;var material=AssetDatabase.LoadAssetAtPath<Material>(path);if(!material)continue;
   var baseProp=Saved(material,"m_TexEnvs","_BaseMap");Texture baseMap=null;Vector2 scale=Vector2.one,offset=Vector2.zero;if(baseProp!=null){baseMap=baseProp.FindPropertyRelative("m_Texture").objectReferenceValue as Texture;var s=baseProp.FindPropertyRelative("m_Scale");var o=baseProp.FindPropertyRelative("m_Offset");if(s!=null)scale=s.vector2Value;if(o!=null)offset=o.vector2Value;}
   var colorProp=Saved(material,"m_Colors","_BaseColor");bool hasColor=colorProp!=null;Color color=hasColor?colorProp.colorValue:Color.white;
   var clipProp=Saved(material,"m_Floats","_AlphaClip");bool clip=clipProp!=null&&clipProp.floatValue>.5f;var surfaceProp=Saved(material,"m_Floats","_Surface");bool transparent=surfaceProp!=null&&surfaceProp.floatValue>.5f;
   material.shader=Shader.Find("Standard");material.shaderKeywords=new string[0];
   if(ProjectTexture(baseMap)){material.SetTexture("_MainTex",baseMap);material.SetTextureScale("_MainTex",scale);material.SetTextureOffset("_MainTex",offset);report.baseMaps++;}if(hasColor){material.SetColor("_Color",color);report.baseColors++;}
   var so=new SerializedObject(material);var tex=so.FindProperty("m_SavedProperties.m_TexEnvs");for(int i=0;tex!=null&&i<tex.arraySize;i++){var value=tex.GetArrayElementAtIndex(i).FindPropertyRelative("second.m_Texture");if(value.objectReferenceValue!=null&&!ProjectTexture(value.objectReferenceValue as Texture)){value.objectReferenceValue=null;report.clearedReferences++;}}so.ApplyModifiedPropertiesWithoutUndo();
   if(material.GetTexture("_BumpMap"))material.EnableKeyword("_NORMALMAP");if(material.GetTexture("_EmissionMap"))material.EnableKeyword("_EMISSION");
   if(transparent){material.SetFloat("_Mode",3);material.SetOverrideTag("RenderType","Transparent");material.SetInt("_SrcBlend",(int)BlendMode.One);material.SetInt("_DstBlend",(int)BlendMode.OneMinusSrcAlpha);material.SetInt("_ZWrite",0);material.EnableKeyword("_ALPHAPREMULTIPLY_ON");material.renderQueue=(int)RenderQueue.Transparent;}
   else if(clip){material.SetFloat("_Mode",1);material.SetOverrideTag("RenderType","TransparentCutout");material.SetInt("_SrcBlend",(int)BlendMode.One);material.SetInt("_DstBlend",(int)BlendMode.Zero);material.SetInt("_ZWrite",1);material.EnableKeyword("_ALPHATEST_ON");material.renderQueue=(int)RenderQueue.AlphaTest;}
   else{material.SetFloat("_Mode",0);material.SetOverrideTag("RenderType","");material.SetInt("_SrcBlend",(int)BlendMode.One);material.SetInt("_DstBlend",(int)BlendMode.Zero);material.SetInt("_ZWrite",1);material.renderQueue=-1;}
   EditorUtility.SetDirty(material);report.materials++;
  }
  AssetDatabase.SaveAssets();string evidence=Path.Combine(Directory.GetParent(Application.dataPath).FullName,"Evidence");Directory.CreateDirectory(evidence);File.WriteAllText(Path.Combine(evidence,"material-repair-result.json"),JsonUtility.ToJson(report,true));Debug.Log("MATERIAL_REPAIR "+JsonUtility.ToJson(report));if(Application.isBatchMode)EditorApplication.Exit(0);
 }
}
