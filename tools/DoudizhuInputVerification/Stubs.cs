using System.Collections;
namespace UnityEngine
{
 public class Object { public bool Destroyed; public static void DontDestroyOnLoad(Object o){} public static void Destroy(Object o){o.Destroyed=true;} }
 public class Component : Object { public GameObject gameObject=null!; }
 public class Behaviour : Component { public bool enabled=true; }
 public class GameObject : Object {
  public string name; public bool activeInHierarchy=true; public Transform transform=new();
  public readonly List<Component> Components=new(); public static readonly List<GameObject> All=new();
  public GameObject(string name){this.name=name;All.Add(this);transform.gameObject=this;}
  public T AddComponent<T>() where T:Component,new(){var c=new T{gameObject=this};Components.Add(c);return c;}
  public void SetActive(bool value){activeInHierarchy=value;}
 }
 public class Transform:Component{public Transform? parent;public void SetParent(Transform t,bool b){parent=t;}public bool IsChildOf(Transform t)=>parent==t || parent?.IsChildOf(t)==true;}
 public class RectTransform:Transform{public Vector2 anchorMin,anchorMax,offsetMin,offsetMax;}
 public struct Vector2 {public float x,y;public Vector2(float x,float y){this.x=x;this.y=y;}public static Vector2 zero=>new(0,0);public static Vector2 one=>new(1,1);}
 public struct Color {public float r,g,b,a;public Color(float r,float g,float b,float a){this.r=r;this.g=g;this.b=b;this.a=a;}}
 public enum RenderMode{ScreenSpaceOverlay}
 public enum CursorLockMode{None,Locked,Confined}
 public static class Cursor{public static bool visible;public static CursorLockMode lockState;}
 public static class Time{public static int frameCount;}
 public static class Input{public static Vector2 mousePosition;public static bool anyKey;public static bool[] Mouse=new bool[3],Up=new bool[3];public static bool GetMouseButton(int i)=>Mouse[i];public static bool GetMouseButtonUp(int i)=>Up[i];}
 public class Canvas:Behaviour{public RenderMode renderMode;public bool overrideSorting;public int sortingOrder;}
 public class CanvasRenderer{public bool cullTransparentMesh=true;}
 public static class Debug{public static void LogWarning(object text)=>Console.Error.WriteLine(text);}
}
namespace UnityEngine.UI
{
 public class Image:UnityEngine.Behaviour {public UnityEngine.Color color;public bool raycastTarget;public UnityEngine.CanvasRenderer canvasRenderer=new();}
 public class GraphicRaycaster:UnityEngine.Behaviour{public bool ignoreReversedGraphics;}
}
namespace UnityEngine.EventSystems
{
 public class EventSystem {public static EventSystem? current=new();public UnityEngine.GameObject? currentSelectedGameObject;public void SetSelectedGameObject(UnityEngine.GameObject? o)=>currentSelectedGameObject=o;public void RaycastAll(PointerEventData d,Il2CppSystem.Collections.Generic.List<RaycastResult> hits){}}
 public class PointerEventData {public UnityEngine.Vector2 position;public PointerEventData(EventSystem e){}}
 public struct RaycastResult {public UnityEngine.GameObject gameObject;}
}
namespace MelonLoader
{
 public static class MelonCoroutines
 {
  public static List<IEnumerator> Running=new();
  public static object Start(IEnumerator e){if(e.MoveNext())Running.Add(e);return e;}
  public static void Step(){UnityEngine.Time.frameCount++;foreach(var e in Running.ToArray())if(!e.MoveNext())Running.Remove(e);}
 }
}
namespace Il2Cpp
{
 public class UIStateProperty {public bool ActiveMouse,CloseCamera,BlockingCameraMouseWheel,BlockingShortcut,BlockingLeftJoystick,BlockingRightJoystick,CloseJoystickUI,PauseActive;public float CloseCameraDelay;}
 public static class UIStateManager
 {
  public static Dictionary<string,UIStateProperty>? UIStateData=new(); public static int Adds,Removes,Updates;
   public static bool FailAdd,RetainAfterTryRemove;
  public static void AddState(string key,UIStateProperty p){if(FailAdd)throw new InvalidOperationException("simulated failure");UIStateData![key]=p;Adds++;}
   public static bool TryRemoveState(string key){Removes++;return RetainAfterTryRemove?UIStateData!.ContainsKey(key):UIStateData!.Remove(key);}
  public static void ForceUpdate(){Updates++;UnityEngine.Cursor.visible=GetState().ActiveMouse;UnityEngine.Cursor.lockState=GetState().ActiveMouse?UnityEngine.CursorLockMode.None:UnityEngine.CursorLockMode.Locked;}
  public static UIStateProperty GetState()=>new(){ActiveMouse=UIStateData?.Values.Any(v=>v.ActiveMouse)==true,CloseCamera=UIStateData?.Values.Any(v=>v.CloseCamera)==true,BlockingShortcut=UIStateData?.Values.Any(v=>v.BlockingShortcut)==true};
 }
}
namespace Il2CppSystem.Collections.Generic {public class List<T>:System.Collections.Generic.List<T>{}}
