// Managed test doubles only. The production module compiles against real Unity IL2CPP libraries.
namespace UnityEngine
{
    public class Object
    {
        public string name = "";
        public static int Instantiations, Destroys;
        public static GameObject Instantiate(GameObject prefab) { Instantiations++; return new GameObject { name = prefab.name }; }
        public static void Destroy(Object value) { Destroys++; }
        public T? TryCast<T>() where T : class => this as T;
    }
    public class GameObject : Object
    {
        public Transform transform = new();
        public bool Active;
        public void SetActive(bool active) { Active = active; }
        public T[] GetComponentsInChildren<T>(bool inactive) where T : class => typeof(T) == typeof(Renderer) ? new[] { (T)(object)new Renderer() } : System.Array.Empty<T>();
        public T AddComponent<T>() where T : new() => new();
    }
    public class Transform
    {
        public Vector3 position; public Quaternion rotation;
        public void SetParent(object? parent, bool world) { }
        public Vector3 InverseTransformPoint(Vector3 point) => point;
    }
    public struct Vector3
    {
        public float x, y, z;
        public Vector3(float a, float b, float c) { x = a; y = b; z = c; }
        public static Vector3 zero => new();
        public static Vector3 operator +(Vector3 a, Vector3 b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
        public static Vector3 Scale(Vector3 a, Vector3 b) => new(a.x * b.x, a.y * b.y, a.z * b.z);
    }
    public struct Quaternion { public static Quaternion Euler(float x, float y, float z) => new(); }
    public struct Bounds { public Vector3 center, size, extents; public Bounds(Vector3 c, Vector3 s) { center = c; size = s; extents = s; } public void Encapsulate(Vector3 p) { } }
    public struct Color
    {
        public float r, g, b, a;
        public Color(float r, float g, float b, float a = 1) { this.r = r; this.g = g; this.b = b; this.a = a; }
        public static Color white => new(1, 1, 1, 1);
    }
    public class Texture : Object { }
    public class Texture2D : Texture { public static Texture2D whiteTexture { get; } = new() { name = "white" }; }
    public class Shader : Object { public bool isSupported = true; public static Shader Find(string name) => new() { name = name }; }
    public class Material : Object
    {
        public Shader shader;
        public int renderQueue;
        public int passCount => 1;
        public Material(Shader shader) { this.shader = shader; }
        public void SetFloat(string property, float value) { }
        public void SetOverrideTag(string tag, string value) { }
        public void CopyPropertiesFromMaterial(Material source) { }
        public bool HasProperty(string key) => true;
        public Texture GetTexture(string key) => new();
        public Vector3 GetTextureScale(string key) => new();
        public Vector3 GetTextureOffset(string key) => new();
        public Color GetColor(string key) => new();
        public void SetTexture(string key, Texture texture) { }
        public void SetTextureScale(string key, Vector3 value) { }
        public void SetTextureOffset(string key, Vector3 value) { }
        public void SetColor(string key, Color value) { }
    }
    public class Renderer : Object
    {
        public Material[] sharedMaterials = { new(new Shader()) { name = "Stone" } };
        public Rendering.ShadowCastingMode shadowCastingMode;
        public bool receiveShadows;
        public Bounds bounds;
    }
    public class Collider : Object { }
    public class BoxCollider : Collider { public Vector3 center, size; }
    public class AssetBundle : Object
    {
        public static int Loads, Unloads, LastThread;
        public static AssetBundle LoadFromFile(string path) { LastThread = System.Environment.CurrentManagedThreadId; Loads++; return new(); }
        public Object LoadAsset(string name) => new GameObject();
        public void Unload(bool all) { Unloads++; }
    }
}
namespace UnityEngine.Rendering
{
    public enum ShadowCastingMode { On }
    public enum CullMode { Off = 0, Front = 1, Back = 2 }
    public enum BlendMode { Zero = 0, One = 1 }
}
namespace UnityEngine.SceneManagement
{
    public struct Scene
    {
        public string name; public bool isLoaded; public int handle;
        public bool IsValid() => handle > 0;
    }
    public static class SceneManager
    {
        public static Scene Current;
        public static Scene GetActiveScene() => Current;
        public static void MoveGameObjectToScene(UnityEngine.GameObject instance, Scene scene) { }
    }
}
