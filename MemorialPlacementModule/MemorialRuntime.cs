using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace MemorialPlacementModule;

/// <summary>All Unity calls belong to the creating (ILogic) thread. Preparation is pure background I/O.</summary>
internal sealed class MemorialRuntime : IDisposable
{
    private readonly Action<string> _report;
    private readonly Func<CancellationToken, Task<PreparedMemorial>> _prepare;
    private readonly int _unityThread = Environment.CurrentManagedThreadId;
    private CancellationTokenSource? _cancel;
    private Task<PreparedMemorial>? _preparing;
    private PreparedMemorial? _prepared;
    private AssetBundle? _bundle;
    private GameObject? _instance;
    private MemorialInteraction? _interaction;
    private int _actionId;
    private DateTime _nextActionAttempt;
    private readonly List<Material> _materials = new();
    private bool _disposed;
    private int _sceneHandle = int.MinValue;
    private int _failures;
    private DateTime _nextAttempt;
    private string _phase = "created";
    private string _error = "";

    internal MemorialRuntime(Action<string> report, Func<CancellationToken, Task<PreparedMemorial>> prepare)
    { _report = report; _prepare = prepare; }

    internal string Status => $"state={_phase}, scene={_prepared?.Config.Scene ?? "pending"}, placed={_instance != null}, position={_instance?.transform.position.ToString() ?? "none"}, yaw={_prepared?.Config.Yaw}, renderers={(_instance != null ? _instance.GetComponentsInChildren<Renderer>(true).Length : 0)}, retries={_failures}, next_retry_utc={_nextAttempt:O}, error={_error}, action_id={_actionId}, {_interaction?.Status ?? "interaction_pending"}";

    internal void Start() { AssertThread(); Reload(); }

    internal void Reload()
    {
        AssertThread();
        if (_disposed) return;
        CancelPreparation();
        CleanupPlacement();
        _prepared = null;
        _failures = 0;
        _error = "";
        _nextAttempt = DateTime.MinValue;
        BeginPreparation();
    }

    private void BeginPreparation()
    {
        _cancel = new CancellationTokenSource();
        var token = _cancel.Token;
        _phase = "downloading";
        // Never run the downloader synchronously on the Unity thread, including its pre-await work.
        _preparing = Task.Run(() => _prepare(token), token);
    }

    internal void Update()
    {
        AssertThread();
        if (_disposed) return;
        try
        {
            if (_preparing != null && _preparing.IsCompleted)
            {
                var completed = _preparing;
                _preparing = null;
                _cancel?.Dispose();
                _cancel = null;
                _prepared = completed.GetAwaiter().GetResult();
                _failures = 0;
                _error = "";
                _nextAttempt = DateTime.MinValue;
                _phase = "waiting_scene";
            }
            if (_prepared == null)
            {
                if (_preparing == null && DateTime.UtcNow >= _nextAttempt) BeginPreparation();
                return;
            }
            var config = _prepared.Config;
            var scene = SceneManager.GetActiveScene();
            var inScene = config.Enabled && scene.IsValid() && scene.isLoaded &&
                string.Equals(scene.name, config.Scene, StringComparison.Ordinal);
            if (!inScene || (_sceneHandle != int.MinValue && _sceneHandle != scene.handle))
            {
                CleanupPlacement();
                _phase = config.Enabled ? "waiting_scene" : "disabled";
            }
            if (!inScene) return;
            if (_instance == null && DateTime.UtcNow >= _nextAttempt) Place(scene);
            if (_instance != null && _interaction == null && DateTime.UtcNow >= _nextActionAttempt)
            {
                _nextActionAttempt = DateTime.UtcNow.AddSeconds(5);
                try
                {
                    _actionId = MemorialAction.Resolve(_report);
                    if (_actionId > 0)
                        _interaction = new MemorialInteraction(_instance, () => MemorialAction.Play(_actionId, _report), _report);
                    else _report("等待游戏动作配置：尚未匹配到跪下捶地");
                }
                catch (Exception ex) { _report("祭奠动作准备失败：" + ex.GetBaseException().Message); }
            }
            _interaction?.Update();
        }
        catch (Exception ex)
        {
            CleanupPlacement();
            _error = ex.GetBaseException().Message;
            // Refresh server configuration on retry, allowing an operator to fix a bad bundle/version.
            _prepared = null;
            _phase = "retry_wait";
            _failures++;
            _nextAttempt = DateTime.UtcNow.AddSeconds(Math.Min(60, Math.Pow(2, Math.Min(_failures, 6))));
            _report("墓碑准备/放置失败，将自动重试：" + _error);
        }
    }

    private void Place(Scene scene)
    {
        var prepared = _prepared!;
        var config = prepared.Config;
        _phase = "loading_bundle";
        // This executes only in OnUpdate. Network I/O and SHA256 have already finished off-thread.
        // Synchronous Unity loads avoid orphan AssetBundleCreateRequests when a module unloads.
        _bundle = AssetBundle.LoadFromFile(prepared.BundlePath);
        if (_bundle == null) throw new InvalidOperationException("AssetBundle 加载失败：" + prepared.BundlePath);
        var prefab = _bundle.LoadAsset(config.Prefab)?.TryCast<GameObject>();
        if (prefab == null) throw new InvalidOperationException("Bundle 内找不到 GameObject prefab：" + config.Prefab);
        _instance = UnityEngine.Object.Instantiate(prefab);
        _instance.name = "MemorialPlacement_Runtime";
        _instance.SetActive(false);
        _instance.transform.SetParent(null, false);
        SceneManager.MoveGameObjectToScene(_instance, scene);
        _instance.transform.position = new Vector3(config.Position.X, config.Position.Y, config.Position.Z);
        _instance.transform.rotation = Quaternion.Euler(0, config.Yaw, 0);
        RepairMaterials(_instance, config);
        if (config.AddCollider && _instance.GetComponentsInChildren<Collider>(true).Length == 0)
        {
            // Bounds are combined in root-local coordinates; do not assume prefab pivot is its centre.
            var renderers = _instance.GetComponentsInChildren<Renderer>(true).ToArray();
            if (renderers.Length > 0)
            {
                var bounds = new Bounds();
                var first = true;
                foreach (var renderer in renderers)
                {
                    var world = renderer.bounds;
                    for (var corner = 0; corner < 8; corner++)
                    {
                        var p = world.center + Vector3.Scale(world.extents,
                            new Vector3((corner & 1) == 0 ? -1 : 1, (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));
                        p = _instance.transform.InverseTransformPoint(p);
                        if (first) { bounds = new Bounds(p, Vector3.zero); first = false; }
                        else bounds.Encapsulate(p);
                    }
                }
                var collider = _instance.AddComponent<BoxCollider>();
                collider.center = bounds.center;
                collider.size = bounds.size;
            }
        }
        _sceneHandle = scene.handle;
        _instance.SetActive(true);
        _phase = "placed";
        _error = "";
        _failures = 0;
        _report($"墓碑已放置：scene={scene.name}, position={_instance.transform.position}, yaw={config.Yaw}");
    }

    private void RepairMaterials(GameObject root, MemorialConfig config)
    {
        Shader? lit = null;
        Shader? unlit = null;
        var renderers = root.GetComponentsInChildren<Renderer>(true).ToArray();
        if (renderers.Length == 0) throw new InvalidOperationException("墓碑prefab内没有Renderer");
        foreach (var renderer in renderers)
        {
            var slots = renderer.sharedMaterials.ToArray();
            for (var i = 0; i < slots.Length; i++)
            {
                var source = slots[i];
                if (source == null) throw new InvalidOperationException("墓碑存在缺失材质：" + renderer.name);
                var face = Matches(config.FaceMaterialNames, source.name) || Matches(config.FaceRendererNames, renderer.name);
                var shader = face
                    ? unlit ??= RequireShader("Universal Render Pipeline/Unlit", "Unlit/Texture")
                    : lit ??= RequireShader("Universal Render Pipeline/Lit");
                // Built-in material keywords and saved properties must not be copied into URP.
                var target = new Material(shader) { name = "MemorialRuntime_" + source.name, renderQueue = 2000 };
                _materials.Add(target);
                foreach (var key in new[] { "_BaseMap", "_MainTex" })
                    if (target.HasProperty(key)) target.SetTexture(key, Texture2D.whiteTexture);
                SetFloat(target, "_Surface", 0);
                SetFloat(target, "_AlphaClip", 0);
                SetFloat(target, "_Cull", (float)CullMode.Off);
                SetFloat(target, "_ZWrite", 1);
                SetFloat(target, "_SrcBlend", (float)BlendMode.One);
                SetFloat(target, "_DstBlend", (float)BlendMode.Zero);
                SetFloat(target, "_Metallic", 0);
                SetFloat(target, "_Smoothness", .15f);
                target.SetOverrideTag("RenderType", "Opaque");
                var textureKey = source.HasProperty("_BaseMap") && source.GetTexture("_BaseMap") != null ? "_BaseMap" : "_MainTex";
                var texture = source.HasProperty(textureKey) ? source.GetTexture(textureKey) : null;
                foreach (var key in new[] { "_BaseMap", "_MainTex" })
                {
                    if (!target.HasProperty(key) || texture == null) continue;
                    target.SetTexture(key, texture);
                    target.SetTextureScale(key, source.GetTextureScale(textureKey));
                    target.SetTextureOffset(key, source.GetTextureOffset(textureKey));
                }
                // This asset has a fixed grey-white stone finish; never inherit foreign shader defaults.
                var color = face ? Color.white : new Color(.78f, .80f, .81f, 1);
                foreach (var key in new[] { "_BaseColor", "_Color" }) if (target.HasProperty(key)) target.SetColor(key, color);
                if (face && texture == null) throw new InvalidOperationException("碑面材质缺少 _BaseMap/_MainTex 贴图：" + source.name);
                _report($"材质：{renderer.name}/{source.name} → {shader.name}, texture={(texture == null ? "white" : texture.name)}, color={color}, passes={target.passCount}");
                slots[i] = target;
            }
            renderer.sharedMaterials = slots;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
        }
    }

    private static void SetFloat(Material material, string property, float value)
    {
        if (material.HasProperty(property)) material.SetFloat(property, value);
    }

    private static bool Matches(string[] names, string actual) => names.Any(name =>
        string.Equals(name, actual, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name + " (Instance)", actual, StringComparison.OrdinalIgnoreCase));

    private static Shader RequireShader(params string[] names)
    {
        foreach (var name in names)
        {
            var shader = Shader.Find(name);
            if (shader != null && shader.isSupported) return shader;
        }
        throw new InvalidOperationException("缺少兼容 Shader，请在 bundle 中保留：" + string.Join(" / ", names));
    }

    private void CleanupPlacement()
    {
        _interaction?.Dispose();
        _interaction = null;
        _actionId = 0;
        _nextActionAttempt = DateTime.MinValue;
        if (_instance != null) { _instance.SetActive(false); UnityEngine.Object.Destroy(_instance); }
        _instance = null;
        foreach (var material in _materials) if (material != null) UnityEngine.Object.Destroy(material);
        _materials.Clear();
        if (_bundle != null) _bundle.Unload(true);
        _bundle = null;
        _sceneHandle = int.MinValue;
    }

    private void CancelPreparation()
    {
        _cancel?.Cancel();
        _cancel?.Dispose();
        _cancel = null;
        if (_preparing != null)
            _ = _preparing.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        _preparing = null;
    }

    public void Dispose()
    {
        AssertThread();
        if (_disposed) return;
        _disposed = true;
        CancelPreparation();
        CleanupPlacement();
        _prepared = null;
        _phase = "unloaded";
    }

    private void AssertThread()
    {
        if (Environment.CurrentManagedThreadId != _unityThread)
            throw new InvalidOperationException("MemorialRuntime 必须从 ILogic Unity 主线程调用");
    }
}
