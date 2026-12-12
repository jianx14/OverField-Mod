using ArcadeModule.Protocol;
using Il2Cpp;
using Il2CppInutan;
using mod;
using UnityEngine;
using Object=UnityEngine.Object;
namespace ArcadeModule;
internal sealed class ArcadeWorld : IDisposable
{
 static readonly Vector3 Ground=new(38.19f,-5.87f,36.82f);
 readonly GameObject?[] _tiles=new GameObject?[ArcadeProtocol.BlockCount];
 readonly int[] _order=new int[ArcadeProtocol.BlockCount];
 readonly int[] _states=Enumerable.Repeat(-1,ArcadeProtocol.BlockCount).ToArray();
 GameObject? _root;
 ResLoader? _loader;
 Material? _blue,_red,_gold;
 Vector3 _returnPosition; Quaternion _returnRotation;
 bool _saved,_cameraSaved,_controllerEnabled;
 int _scene;
 public bool SceneChanged => _saved && UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle!=_scene;
 Transform? _camera; Vector3 _cameraPos; Quaternion _cameraRot;
 public bool HasFallen => TipMsgCore.i?.mainplayer!=null && TipMsgCore.i.mainplayer.transform.position.y<Ground.y+30;
 public void Begin(int seed,int slot)
 {
  Restore(); var motor=TipMsgCore.i.mainplayer; _returnPosition=motor.transform.position; _returnRotation=motor.transform.rotation; _saved=true; _scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle;
  _root=new GameObject("ModArcade_Transient");
  var shader=Shader.Find("Universal Render Pipeline/Lit")??Shader.Find("Standard");
  _blue=new Material(shader){color=new Color(.25f,.72f,1)}; _red=new Material(shader){color=Color.red}; _gold=new Material(shader){color=new Color(1,.72f,.12f)};
  GameObject? prefab=null;
  try { _loader=ResLoader.Allocate(ResLoader.ResLoaderMode.Custom); prefab=_loader.Load<GameObject>("Model/Furniture/特殊家具/BuildingBlockCube_Blue.prefab"); } catch(Exception e) { MelonLoader.MelonLogger.Warning("[Arcade] 方块资源不可用，使用Unity方块："+e.Message); }
  for(int i=0;i<_tiles.Length;i++)
  {
   _order[i]=ArcadeProtocol.BlockAtStep(seed,i); _states[i]=-1;
   var tile=GameObject.CreatePrimitive(PrimitiveType.Cube); tile.name="ArcadeFloor_"+i; tile.transform.SetParent(_root.transform,false);
   tile.transform.position=Ground+new Vector3((i%9-4)*3,39.5f,(i/9-4)*3); tile.transform.localScale=new Vector3(2.98f,1,2.98f);
   tile.GetComponent<Renderer>().sharedMaterial=_blue;
   if(prefab!=null)
   {
    // Only clone the visual mesh, never furniture/network behaviour or prefab colliders.
    var meshes=prefab.GetComponentsInChildren<MeshFilter>(true);
    if(meshes.Length>0 && meshes[0].sharedMesh!=null)
    {
     var visual=new GameObject("OriginalBlockVisual"); visual.transform.SetParent(tile.transform,false);
     visual.AddComponent<MeshFilter>().sharedMesh=meshes[0].sharedMesh;
     visual.AddComponent<MeshRenderer>().sharedMaterial=_blue;
     var bounds=meshes[0].sharedMesh.bounds;
     if(bounds.size.x>.001f && bounds.size.y>.001f && bounds.size.z>.001f)
     {
      visual.transform.localScale=new Vector3(1/bounds.size.x,1/bounds.size.y,1/bounds.size.z);
      visual.transform.localPosition=-Vector3.Scale(bounds.center,visual.transform.localScale);
      tile.GetComponent<Renderer>().enabled=false;
     }
     else Object.Destroy(visual);
    }
   }
   _tiles[i]=tile;
  }
  motor.SetPositionAndRotation(Ground+new Vector3((slot%4-2)*3,41,(slot/4-2)*3),Quaternion.identity,true);
 }
 public void Tick(long elapsed)
 {
  for(int step=0;step<_order.Length;step++)
  {
   int index=_order[step]; int state=elapsed<step*ArcadeProtocol.StepMs ? 0 : elapsed<step*ArcadeProtocol.StepMs+ArcadeProtocol.WarningMs ? 1:2;
   if(_states[index]>=state)continue; _states[index]=state; var tile=_tiles[index]; if(tile==null)continue;
   tile.SetActive(state!=2); if(state!=2) { tile.GetComponent<Renderer>().sharedMaterial=state==1?_red:_blue; foreach(var r in tile.GetComponentsInChildren<MeshRenderer>()) r.sharedMaterial=state==1?_red:_blue; }
  }
 }
 readonly List<Unit> _dancers=new();
 public void Award(int rank,int dance,Newtonsoft.Json.Linq.JArray? ranking=null,string selfId="")
 {
  if(!_saved) { var motor=TipMsgCore.i.mainplayer; _returnPosition=motor.transform.position; _returnRotation=motor.transform.rotation; _scene=UnityEngine.SceneManagement.SceneManager.GetActiveScene().handle; _saved=true; }
  ClearTiles(); if(_root==null) _root=new GameObject("ModArcade_Podium");
  for(int i=0;i<3;i++)
  {
   float height=i==0?1.8f:i==1?1.2f:.6f;
   var block=GameObject.CreatePrimitive(PrimitiveType.Cube); block.name="Podium_Rank"+(i+1); block.transform.SetParent(_root.transform,false);
   block.transform.position=Ground+new Vector3(i==0?0:i==1?-3:3,height/2,0); block.transform.localScale=new Vector3(2.7f,height,2.7f); if(_gold!=null)block.GetComponent<Renderer>().sharedMaterial=_gold;
  }
  if(rank>=1 && rank<=3)
  {
   var motor=TipMsgCore.i.mainplayer;
   motor.SetPositionAndRotation(Ground+new Vector3(rank==1?0:rank==2?-3:3,rank==1?1.85f:rank==2?1.25f:.65f,0),Quaternion.Euler(0,180,0),true);
   UnitEmotionSystem.Instance.PlayEmotionAction(motor.GetComponent<Unit>(),new[]{3280,3285,3290,3295}[Math.Clamp(dance,0,3)],false);
  }
  else
  {
   // Eliminated players remain safely at ground during the ceremony.
   TipMsgCore.i.mainplayer.SetPosition(Ground+new Vector3(0,.2f,-7));
  }
  if(ranking!=null) foreach(var player in ranking)
  {
   if((string?)player["id"]==selfId || ((int?)player["rank"]??0)>3) continue;
   string nick=(string?)player["nick"]??"";
   if(TipMsgCore.i.players.TryGetValue(nick,out var transform) && transform!=null)
   {
    var unit=transform.GetComponent<Unit>(); if(unit==null)continue;
    UnitEmotionSystem.Instance.PlayEmotionAction(unit,new[]{3280,3285,3290,3295}[Math.Clamp((int?)player["danceIndex"]??0,0,3)],false); _dancers.Add(unit);
   }
  }
  var cs=CameraSystem.Instance;
  if(cs?.MainCamera!=null)
  {
   _camera=cs.MainCamera.transform; _cameraPos=_camera.position; _cameraRot=_camera.rotation; _cameraSaved=true;
   _controllerEnabled=cs._MainCameraController!=null && cs._MainCameraController.enabled; if(cs._MainCameraController!=null)cs._MainCameraController.enabled=false;
   _camera.position=Ground+new Vector3(0,6,-13); _camera.rotation=Quaternion.LookRotation(Ground+new Vector3(0,2,0)-_camera.position);
  }
 }
 void ClearTiles() { foreach(var tile in _tiles) if(tile!=null) Object.Destroy(tile); Array.Clear(_tiles,0,_tiles.Length); }
 public void Restore()
 {
  foreach(var unit in _dancers) if(unit!=null) UnitEmotionSystem.Instance.StopEmotionAction(unit); _dancers.Clear();
  if(_cameraSaved) { if(_camera!=null) {_camera.position=_cameraPos;_camera.rotation=_cameraRot;} if(CameraSystem.Instance?._MainCameraController!=null)CameraSystem.Instance._MainCameraController.enabled=_controllerEnabled; _cameraSaved=false; }
  if(_saved && !SceneChanged && TipMsgCore.i?.mainplayer!=null) { UnitEmotionSystem.Instance.StopEmotionAction(TipMsgCore.i.mainplayer.GetComponent<Unit>()); TipMsgCore.i.mainplayer.SetPositionAndRotation(_returnPosition,_returnRotation,true); } _saved=false;
  ClearTiles(); if(_root!=null)Object.Destroy(_root);_root=null;
  if(_blue!=null)Object.Destroy(_blue); if(_red!=null)Object.Destroy(_red); if(_gold!=null)Object.Destroy(_gold); _blue=_red=_gold=null;
  _loader?.Recycle();_loader=null;
 }
 public void Dispose()=>Restore();
}
