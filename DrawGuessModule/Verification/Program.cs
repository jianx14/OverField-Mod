using DrawGuessModule;
using Il2Cpp;
using UnityEngine;
using UnityEngine.SceneManagement;

int passed = 0;
void Check(bool condition, string name) { if (!condition) throw new Exception(name); passed++; }
void Reset() { UIMainManager.Active.Clear(); SceneManager.Current = new Scene(1); mod.TipMsgCore.i = new(); PlayerSystem.Instance = new(); }
Reset();
var root = new GameObject();
var player = mod.TipMsgCore.i.mainplayer!;
int clicks = 0;
using var interaction = new EaselInteraction(root, "测试画架", () => clicks++, _ => { });
interaction.Update(); Check(UIMainManager.Active.Count == 0, "disabled initially");
interaction.SetEnabled(true);
player.transform.position = new(2.5f, 2f, 0);
interaction.Update(); Check(UIMainManager.Active.Count == 1, "inclusive horizontal and vertical boundary");
var data = UIMainManager.Active[root.GetInstanceID()];
Check(data.KeyParameter == root && data.Buttons[0].ButtonText == "测试画架", "root and parameterized label");
var callback = data.Buttons[0].OnClickCallback!;
callback(new()); callback(new()); Check(clicks == 1, "native callback and cooldown");
player.transform.position = new(2.501f, 0, 0); interaction.Update(); Check(UIMainManager.Active.Count == 0, "horizontal leave closes");
callback(new()); Check(clicks == 1, "stale callback outside range ignored");
player.transform.position = new(0, 2.001f, 0); interaction.Update(); Check(UIMainManager.Active.Count == 0, "vertical outside ignored");
player.transform.position = new(0, -2f, 0); interaction.Update(); Check(UIMainManager.Active.Count == 1, "negative height boundary");
interaction.SetEnabled(false); Check(UIMainManager.Active.Count == 0, "panel disable closes immediately");
callback(new()); Check(clicks == 1, "disabled callback ignored");
interaction.SetEnabled(true); interaction.Update();
Check(UIMainManager.Active.Count == 1, "reenable registers");
mod.TipMsgCore.i.mainplayer = new(); interaction.Update();
Check(UIMainManager.Active[root.GetInstanceID()] != data, "player replacement creates fresh registration");
mod.TipMsgCore.i.mainplayer = null; interaction.Update(); Check(UIMainManager.Active.Count == 0, "player removed closes");
mod.TipMsgCore.i.mainplayer = new(); interaction.Update();
root.activeInHierarchy = false; interaction.Update(); Check(UIMainManager.Active.Count == 0, "inactive model closes");
root.activeInHierarchy = true; interaction.Update();
SceneManager.Current = new Scene(2); interaction.Update();
Check(UIMainManager.Active.Count == 0 && !interaction.IsCurrentScene, "scene switch closes and marks old model");
SceneManager.Current = new Scene(1); interaction.Update();
root.scene = new Scene(1) { isLoaded = false }; interaction.Update(); Check(UIMainManager.Active.Count == 0, "unloaded root scene closes");
root.scene = new Scene(1); interaction.Update();
var secondRoot = new GameObject(); int secondClicks = 0;
using var second = new EaselInteraction(secondRoot, "另一个", () => secondClicks++, _ => { });
second.SetEnabled(true); second.Update(); Check(UIMainManager.Active.Count == 2, "independent easel keys");
UIMainManager.Active[secondRoot.GetInstanceID()].Buttons[0].OnClickCallback!(new());
Check(secondClicks == 1 && clicks == 1, "independent callbacks");
interaction.Dispose(); Check(UIMainManager.Active.Count == 1, "dispose only its own registration");
callback(new()); interaction.SetEnabled(true); interaction.Update(); Check(clicks == 1 && UIMainManager.Active.Count == 1, "disposed interaction cannot reopen or call back");
interaction.Dispose(); second.Dispose(); Check(UIMainManager.Active.Count == 0, "idempotent disposal");
Reset();
using var invalid = new EaselInteraction(new GameObject(), "invalid", () => { }, _ => { });
invalid.SetEnabled(true); mod.TipMsgCore.i.mainplayer!.transform.position = new(float.NaN, 0, 0); invalid.Update();
Check(UIMainManager.Active.Count == 0, "nonfinite position ignored");
Reset();
var chessRoot = new GameObject { scene = new Scene(99) }; // Persistent root lives outside the active game scene.
int chessClicks = 0;
using var chess = new ChineseChessModule.ChessInteraction(chessRoot, () => chessClicks++, _ => { });
chess.Update(false); Check(UIMainManager.Active.Count == 0, "chess panel disable");
mod.TipMsgCore.i.mainplayer!.transform.position = new(2.5f, 2f, 0);
chess.Update(true); Check(UIMainManager.Active.Count == 1, "chess DDOL root and range boundary");
var chessClick = UIMainManager.Active[chessRoot.GetInstanceID()].Buttons[0].OnClickCallback!;
chess.Update(false); chessClick(new()); Check(chessClicks == 0 && UIMainManager.Active.Count == 0, "chess stale callback after panel disabled");
chess.Update(true); mod.TipMsgCore.i.mainplayer!.transform.position = new(2.501f, 0, 0); chess.Update(true);
Check(UIMainManager.Active.Count == 0, "chess horizontal leave");
mod.TipMsgCore.i.mainplayer!.transform.position = new(0, 2.001f, 0); chess.Update(true);
Check(UIMainManager.Active.Count == 0, "chess vertical leave");
mod.TipMsgCore.i.mainplayer!.transform.position = new(0, 0, 0); chess.Update(true);
SceneManager.Current = new Scene(2); chess.Update(true); chessClick(new());
Check(UIMainManager.Active.Count == 0 && chessClicks == 0, "chess scene switch rejects stale callback");
SceneManager.Current = new Scene(1); chess.Update(true);
chessClick(new()); chessClick(new()); Check(chessClicks == 1, "chess callback and cooldown");
chess.Dispose(); chessClick(new()); chess.Update(true);
Check(UIMainManager.Active.Count == 0 && chessClicks == 1, "chess disposed callback ignored");
// A failed native close must still disable callbacks immediately when the panel opens.
Reset();
var failureRoot = new GameObject(); int failureClicks = 0;
using var failure = new ChineseChessModule.ChessInteraction(failureRoot, () => failureClicks++, _ => { });
failure.Update(true);
var failedCloseCallback = UIMainManager.Active[failureRoot.GetInstanceID()].Buttons[0].OnClickCallback!;
UIMainManager.ThrowOnClose = true; failure.Update(false); failedCloseCallback(new());
Check(failureClicks == 0, "chess failed native close cannot activate disabled callback");
UIMainManager.ThrowOnClose = false; failure.Update(false); Check(UIMainManager.Active.Count == 0, "chess retries failed close");
Console.WriteLine($"PASS: {passed} native interaction lifecycle assertions (actual EaselInteraction.cs and ChessInteraction.cs with Unity/IL2CPP stubs)");

namespace UnityEngine
{
    public class GameObject
    {
        private static int next; private readonly int key = ++next;
        public int GetInstanceID() => key;
        public bool activeInHierarchy = true;
        public Transform transform = new();
        public Scene scene = SceneManager.Current;
    }
    public class Transform { public Vector3 position; }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float x, float y, float z) { this.x=x; this.y=y; this.z=z; }
        public static Vector3 up => new(0,1,0);
        public float sqrMagnitude => x*x+y*y+z*z;
        public static Vector3 operator -(Vector3 a, Vector3 b) => new(a.x-b.x,a.y-b.y,a.z-b.z);
    }
    public struct Quaternion { public static Quaternion LookRotation(Vector3 direction, Vector3 up) => new(); }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public int handle; public bool isLoaded;
        public Scene(int handle) { this.handle=handle; isLoaded=true; }
        public bool IsValid() => handle != 0;
    }
    public static class SceneManager { public static Scene Current = new(1); public static Scene GetActiveScene() => Current; }
}
namespace Il2CppSystem { public class Object { } }
namespace Il2CppSystem.Collections.Generic { public class List<T> : System.Collections.Generic.List<T> { } }
namespace Il2CppInutan { public delegate void Callback<T>(T parameter); }
namespace Il2CppInterop.Runtime
{
    public static class DelegateSupport
    {
        public static T ConvertDelegate<T>(Delegate source) where T : Delegate => (T)Delegate.CreateDelegate(typeof(T), source.Target, source.Method);
    }
}
namespace Il2Cpp
{
    public static class UI_Main_Define { public enum eInteractionType { Default } }
    public class PlayerSystem { public static PlayerSystem? Instance = new(); }
    public static class UIMainDefine
    {
        public class InteractionButtonsData
        {
            public int KeyID, Priority; public GameObject? KeyParameter;
            public Il2CppSystem.Collections.Generic.List<ButtonProperty> Buttons = new();
            public class ButtonProperty
            {
                public UI_Main_Define.eInteractionType ButtonType;
                public bool isMainButton, isLongPress, isLock;
                public string? ButtonText; public GameObject? OnClickParameter;
                public Il2CppInutan.Callback<Il2CppSystem.Object>? OnClickCallback;
            }
        }
    }
    public static class UIMainManager
    {
        public static Dictionary<int, UIMainDefine.InteractionButtonsData> Active = new();
        public static void OpenInteractionButtons(UIMainDefine.InteractionButtonsData data) => Active.Add(data.KeyID, data);
        public static bool ThrowOnClose;
        public static void CloseInteractionButtons(int key) { if (ThrowOnClose) throw new Exception("simulated native close failure"); Active.Remove(key); }
    }
}
namespace mod
{
    public class Player : GameObject { public GameObject gameObject => this; public void SetRotation(Quaternion value) { } }
    public class TipMsgCore { public static TipMsgCore i = new(); public Player? mainplayer = new(); }
}
