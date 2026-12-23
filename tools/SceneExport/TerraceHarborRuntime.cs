using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Rendering.Universal.ShaderGUI;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

// Copy to Assets/Editor in the Unity 2021.3 staging project with URP 12.1.15 installed.
public static class TerraceHarborRuntime
{
    const string ScenePath = "Assets/TerraceHarbor/TerraceHarborStreets.unity";
    const string Generated = "Assets/TerraceHarbor/Runtime";
    const string PrefabPath = Generated + "/TerraceHarborStreets.prefab";
    const string BundleName = "terrace_harbor_streets";
    const string LitName = "Universal Render Pipeline/Lit";

    // The scene remains in the flower garden's native coordinates. Place the six
    // existing garden NPCs on paved public areas, with the café sisters together.
    static readonly (string name, float x, float z, float yaw)[] Anchors =
    {
        ("PlayerSpawn", -55f, -122f, -90f),
        ("Cafe_Aya", -43.5f, -114.9f, 180f),
        ("Cafe_Azusa", -40.8f, -114.9f, 180f),
        ("Grocery_Shelly", -35.9f, -116.0f, 180f),
        ("Clothing_Richard", -31.3f, -116.4f, 180f),
        ("Jewelry_Yuyue", -26.5f, -118.0f, 180f),
        ("Seaside_Changtaishi", -106.5f, -134f, 90f),
    };

    public static void Build() => Run(BuildBundle);
    public static void Verify() => Run(VerifyBundle);
    const string SurfacePath = "Assets/TerraceHarbor/Runtime/TerraceHarborSurface.shader";
    const string SurfaceBundleName = "terrace_harbor_surface";

    public static void BuildSurface() => Run(output =>
    {
        var shader = AssetDatabase.LoadAssetAtPath<Shader>(SurfacePath);
        if (!shader || ShaderUtil.ShaderHasError(shader)) throw new BuildFailedException("Terrace surface shader has errors");
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        var manifest = BuildPipeline.BuildAssetBundles(output, new[]
        {
            new AssetBundleBuild { assetBundleName = SurfaceBundleName, assetNames = new[] { SurfacePath } }
        }, BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode, BuildTarget.StandaloneWindows64);
        if (!manifest || manifest.GetAllDependencies(SurfaceBundleName).Length != 0)
            throw new BuildFailedException("Could not build independent terrace surface shader bundle");
    });

    public static void VerifyGraphics() => Run(output => VerifyGraphics(output, false));
    public static void VerifySurface() => Run(output => VerifyGraphics(output, true));

    static void VerifyGraphics(string output, bool compatibilitySurface)
    {
        var map = LoadBundle(output, out _);
        if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 ||
            !(GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset))
            throw new BuildFailedException("Render verification requires URP on Direct3D11");
        var renderers = map.GetComponentsInChildren<Renderer>(true);
        if (compatibilitySurface)
        {
            var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(Generated + "/BuildRenderer.asset");
            if (!rendererData) throw new BuildFailedException("Missing verification renderer");
            rendererData.depthPrimingMode = DepthPrimingMode.Forced;
            var surfaceBundle = AssetBundle.LoadFromMemory(File.ReadAllBytes(Path.Combine(output, SurfaceBundleName)));
            var surface = surfaceBundle.LoadAsset<Shader>(SurfacePath.ToLowerInvariant());
            if (!surface || !surface.isSupported) throw new BuildFailedException("Compatibility shader is unsupported");
            surfaceBundle.Unload(false);
            var replacements = new Dictionary<Material, Material>();
            foreach (var renderer in renderers)
                renderer.sharedMaterials = renderer.sharedMaterials.Select(source =>
                {
                    if (source.shader.name != LitName) return source;
                    if (!replacements.TryGetValue(source, out var targetMaterial))
                    {
                        targetMaterial = new Material(source) { shader = surface, shaderKeywords = Array.Empty<string>() };
                        if (source.GetTexture("_BaseMap") != targetMaterial.GetTexture("_BaseMap") ||
                            source.GetColor("_BaseColor") != targetMaterial.GetColor("_BaseColor") ||
                            source.GetFloat("_AlphaClip") != targetMaterial.GetFloat("_AlphaClip"))
                            throw new BuildFailedException("Compatibility shader lost a source property");
                        replacements.Add(source, targetMaterial);
                    }
                    return targetMaterial;
                }).ToArray();
            if (replacements.Count != 294) throw new BuildFailedException($"Unexpected compatibility material count {replacements.Count}");
        }
        var shaders = renderers.SelectMany(renderer => renderer.sharedMaterials)
            .Select(material => material.shader).Distinct().ToArray();
        if (shaders.Any(shader => !shader.isSupported)) throw new BuildFailedException("Unsupported shader in graphics verification");

        var sun = new GameObject("Preview sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.intensity = compatibilitySurface ? 0f : 1.4f;
        sun.transform.rotation = Quaternion.Euler(48f, -35f, 0f);
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(0.5f, 0.5f, 0.5f);
        var camera = new GameObject("Preview camera").AddComponent<Camera>();
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = compatibilitySurface ? Color.black : new Color(0.54f, 0.68f, 0.78f);
        camera.farClipPlane = 650f;
        camera.transform.position = new Vector3(-59, 2.8f, -108.2f);
        camera.transform.LookAt(new Vector3(-38.7f, 3.5f, -117.8f));
        var target = RenderTexture.GetTemporary(960, 540, 24);
        var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        camera.targetTexture = target;
        camera.Render();
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
        image.Apply();
        RenderTexture.active = null;
        camera.targetTexture = null;
        RenderTexture.ReleaseTemporary(target);
        var pixels = image.GetPixels32();
        int errorPixels = pixels.Count(pixel => pixel.r > 243 && pixel.g < 12 && pixel.b > 243);
        if (errorPixels > 10 || pixels.Distinct().Take(256).Count() < 256)
            throw new BuildFailedException($"URP render appears empty or has error shaders: {errorPixels} magenta pixels");
        if (compatibilitySurface && pixels.Count(pixel => pixel.r + pixel.g + pixel.b > 75) < pixels.Length / 3)
            throw new BuildFailedException("Compatibility surfaces did not fill the viewport with visible geometry");
        File.WriteAllBytes(Path.Combine(output, compatibilitySurface ? "surface-verify.png" : "urp-verify.png"), image.EncodeToPNG());
        Debug.Log(compatibilitySurface ? "TERRACE_SURFACE_D3D11_OK" : "TERRACE_RUNTIME_D3D11_OK");
    }

    static void Run(Action<string> action)
    {
        try
        {
            var output = Environment.GetEnvironmentVariable("TERRACE_HARBOR_RUNTIME_OUT");
            if (string.IsNullOrWhiteSpace(output)) throw new BuildFailedException("Set TERRACE_HARBOR_RUNTIME_OUT");
            action(Path.GetFullPath(output));
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }

    static void BuildBundle(string output)
    {
        if (Application.unityVersion != "2021.3.45f2c1")
            throw new BuildFailedException("Use the same Unity revision as the game");
        if (!AssetDatabase.IsValidFolder(Generated)) AssetDatabase.CreateFolder("Assets/TerraceHarbor", "Runtime");
        var scene = EditorSceneManager.OpenScene(ScenePath);
        var authoredRoots = scene.GetRootGameObjects();
        var root = new GameObject("TerraceHarborStreets");
        foreach (var authored in authoredRoots)
        {
            if (authored.GetComponent<Camera>() || authored.GetComponent<Light>())
                Object.DestroyImmediate(authored);
            else
                authored.transform.SetParent(root.transform, true);
        }

        foreach (var tread in GameObject.Find("Sakura park main stair").GetComponentsInChildren<BoxCollider>())
            if ((tread.size - Vector3.one).sqrMagnitude > 0.00001f)
                throw new BuildFailedException("Normalize the imported Unity 6 BoxCollider serialization first");

        ConvertMaterials(root);
        RecoverOriginalPlazaCollision(root);
        var anchors = new GameObject("Anchors").transform;
        anchors.SetParent(root.transform, false);
        Physics.SyncTransforms();
        foreach (var entry in Anchors)
        {
            var hit = Ground(entry.x, entry.z);
            var anchor = new GameObject(entry.name).transform;
            anchor.SetParent(anchors, false);
            anchor.SetPositionAndRotation(hit.point + Vector3.up * 0.03f, Quaternion.Euler(0, entry.yaw, 0));
        }
        Validate(root);
        var prefab = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
        if (!prefab) throw new BuildFailedException("Could not serialize the map prefab");

        var rendererDataPath = Generated + "/BuildRenderer.asset";
        var rendererData = AssetDatabase.LoadAssetAtPath<UniversalRendererData>(rendererDataPath);
        if (!rendererData)
        {
            rendererData = ScriptableObject.CreateInstance<UniversalRendererData>();
            AssetDatabase.CreateAsset(rendererData, rendererDataPath);
            ResourceReloader.ReloadAllNullIn(rendererData, UniversalRenderPipelineAsset.packagePath);
        }
        var pipelinePath = Generated + "/BuildPipeline.asset";
        var pipeline = AssetDatabase.LoadAssetAtPath<UniversalRenderPipelineAsset>(pipelinePath);
        if (!pipeline)
        {
            pipeline = UniversalRenderPipelineAsset.Create(rendererData);
            AssetDatabase.CreateAsset(pipeline, pipelinePath);
        }
        GraphicsSettings.renderPipelineAsset = pipeline;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.StandaloneWindows64, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.StandaloneWindows64, new[] { GraphicsDeviceType.Direct3D11 });
        AssetDatabase.SaveAssets();
        Directory.CreateDirectory(output);
        var map = new AssetBundleBuild { assetBundleName = BundleName, assetNames = new[] { PrefabPath } };
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { map },
            BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
            BuildTarget.StandaloneWindows64);
        if (!manifest || manifest.GetAllAssetBundles().Length != 1 || manifest.GetAllDependencies(BundleName).Length != 0)
            throw new BuildFailedException("Expected one standalone map bundle");
        Debug.Log("TERRACE_RUNTIME_BUILT " + new FileInfo(Path.Combine(output, BundleName)).Length);
    }

    static void ConvertMaterials(GameObject root)
    {
        var shader = Shader.Find(LitName);
        if (!shader) throw new BuildFailedException("URP Lit shader is unavailable");
        var converted = new Dictionary<Material, Material>();
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        var originals = renderers.SelectMany(renderer => renderer.sharedMaterials).Distinct()
            .Where(material => material && material.shader.name == "Standard")
            .OrderBy(material => AssetDatabase.GetAssetPath(material), StringComparer.Ordinal).ToArray();
        for (int index = 0; index < originals.Length; index++)
        {
            var source = originals[index];
            var mode = Mathf.RoundToInt(source.GetFloat("_Mode"));
            if (mode < 0 || mode > 3) throw new BuildFailedException("Unknown Standard blend mode: " + source.name);
            var material = new Material(shader) { name = source.name };
            material.SetColor("_BaseColor", source.color);
            material.SetTexture("_BaseMap", source.mainTexture);
            material.SetTextureScale("_BaseMap", source.mainTextureScale);
            material.SetTextureOffset("_BaseMap", source.mainTextureOffset);
            material.SetFloat("_Surface", mode >= 2 ? 1 : 0);
            material.SetFloat("_Blend", mode == 3 ? 1 : 0);
            material.SetFloat("_AlphaClip", mode == 1 ? 1 : 0);
            material.SetFloat("_Cull", mode == 1 ? (float)CullMode.Off : (float)CullMode.Back);
            material.SetFloat("_Smoothness", source.GetFloat("_Glossiness"));
            foreach (var property in new[] { "_Cutoff", "_Metallic", "_BumpScale", "_OcclusionStrength", "_SmoothnessTextureChannel" })
                material.SetFloat(property, source.GetFloat(property));
            foreach (var property in new[] { "_MetallicGlossMap", "_BumpMap", "_OcclusionMap", "_EmissionMap" })
                material.SetTexture(property, source.GetTexture(property));
            material.SetColor("_EmissionColor", source.GetColor("_EmissionColor"));
            material.globalIlluminationFlags = source.globalIlluminationFlags;
            BaseShaderGUI.SetMaterialKeywords(material, LitGUI.SetMaterialKeywords);
            var path = $"{Generated}/Lit-{index:D3}.mat";
            var persistent = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (persistent)
            {
                EditorUtility.CopySerialized(material, persistent);
                EditorUtility.SetDirty(persistent);
                Object.DestroyImmediate(material);
                material = persistent;
            }
            else AssetDatabase.CreateAsset(material, path);
            if (source.mainTexture != material.GetTexture("_BaseMap") || (mode == 1 && !material.IsKeywordEnabled("_ALPHATEST_ON")))
                throw new BuildFailedException("Material conversion lost the texture or alpha test: " + source.name);
            converted.Add(source, material);
        }
        foreach (var renderer in renderers)
            renderer.sharedMaterials = renderer.sharedMaterials.Select(source => converted.TryGetValue(source, out var material) ? material : source).ToArray();
    }

    static void RecoverOriginalPlazaCollision(GameObject root)
    {
        var entry = new Vector3(3.27f, 1.5f, 1.1f);
        Physics.SyncTransforms();
        if (Physics.Raycast(entry, Vector3.down, 2.5f)) return;
        var plaza = GameObject.Find("Original garden plaza");
        if (!plaza || !plaza.transform.IsChildOf(root.transform)) throw new BuildFailedException("Original plaza is missing");
        foreach (var renderer in plaza.GetComponentsInChildren<MeshRenderer>())
        {
            var bounds = renderer.bounds;
            var filter = renderer.GetComponent<MeshFilter>();
            if (!filter || !filter.sharedMesh || renderer.GetComponent<Collider>() || bounds.size.y > 0.55f ||
                bounds.min.y > 0.4f || bounds.max.y < -0.65f || bounds.size.x < 2f || bounds.size.z < 2f ||
                entry.x < bounds.min.x || entry.x > bounds.max.x || entry.z < bounds.min.z || entry.z > bounds.max.z) continue;
            var collider = renderer.gameObject.AddComponent<MeshCollider>();
            collider.sharedMesh = filter.sharedMesh;
            Physics.SyncTransforms();
            if (collider.Raycast(new Ray(entry, Vector3.down), out var hit, 2.15f) && hit.normal.y > 0.94f)
            {
                Debug.Log($"TERRACE_RUNTIME_ORIGINAL_GARDEN_COLLISION {renderer.name} {hit.point.ToString("F3")}");
                return;
            }
            Object.DestroyImmediate(collider);
        }
        Debug.LogWarning("TERRACE_RUNTIME_ORIGINAL_GARDEN_POSITION has no matching plaza collision; player spawn is available via ~map goto");
    }

    static RaycastHit Ground(float x, float z)
    {
        if (!Physics.Raycast(new Vector3(x, 20, z), Vector3.down, out var hit, 28, ~0, QueryTriggerInteraction.Ignore) || hit.normal.y < 0.85f)
            throw new BuildFailedException($"No walkable anchor floor at ({x}, {z})");
        return hit;
    }

    static void Validate(GameObject root)
    {
        var renderers = root.GetComponentsInChildren<Renderer>(true);
        var filters = root.GetComponentsInChildren<MeshFilter>(true);
        var colliders = root.GetComponentsInChildren<Collider>(true);
        var materials = renderers.SelectMany(renderer => renderer.sharedMaterials).Distinct().ToArray();
        var labels = root.GetComponentsInChildren<TextMesh>(true);
        if (renderers.Length != 7295 || filters.Length != 7268 || colliders.Length < 176 || materials.Length != 295 ||
            root.GetComponentsInChildren<Camera>(true).Length != 0 || root.GetComponentsInChildren<AudioListener>(true).Length != 0 ||
            root.GetComponentsInChildren<Light>(true).Length != 0 || filters.Any(filter => !filter.sharedMesh || filter.sharedMesh.vertexCount == 0) ||
            colliders.OfType<MeshCollider>().Any(collider => !collider.sharedMesh) || labels.Length == 0 || labels.Any(label => !label.font) ||
            materials.Any(material => !material || !material.shader || (material.shader.name != LitName && material.shader.name != "GUI/Text Shader")))
            throw new BuildFailedException("Runtime prefab geometry, component or material audit failed");
        var lit = materials.Where(material => material.shader.name == LitName).ToArray();
        int textured = lit.Count(material => material.GetTexture("_BaseMap"));
        int cutouts = lit.Count(material => material.IsKeywordEnabled("_ALPHATEST_ON"));
        if (textured != 174 || cutouts == 0)
            throw new BuildFailedException($"Runtime prefab surface features are incomplete: textured={textured}, cutouts={cutouts}");
        Physics.SyncTransforms();
        foreach (var entry in Anchors)
        {
            var anchor = root.transform.Find("Anchors/" + entry.name);
            if (!anchor) throw new BuildFailedException("Missing manifest anchor: " + entry.name);
            var position = anchor.position;
            var ground = Ground(position.x, position.z);
            var blockers = Physics.OverlapCapsule(position + Vector3.up * 0.36f, position + Vector3.up * 1.48f, 0.25f, ~0, QueryTriggerInteraction.Ignore);
            if (Mathf.Abs(position.y - ground.point.y - 0.03f) > 0.015f || blockers.Length != 0)
                throw new BuildFailedException("Anchor blocked: " + entry.name + " " + string.Join(",", blockers.Select(blocker => blocker.name)));
            Debug.Log($"TERRACE_RUNTIME_ANCHOR Anchors/{entry.name} {position.ToString("F3")} {ground.collider.name}");
        }
        Debug.Log($"TERRACE_RUNTIME_CONTENT renderers={renderers.Length} meshes={filters.Length} colliders={colliders.Length} materials={materials.Length} textured={textured} cutouts={cutouts} labels={labels.Length}");
    }

    static void VerifyBundle(string output)
    {
        var map = LoadBundle(output, out var assetPath);
        Validate(map);
        TerraceHarborDelivery.VerifyStreetsRoutesInOpenScene();
        Debug.Log("TERRACE_RUNTIME_PREFAB=" + assetPath);
        Debug.Log("TERRACE_RUNTIME_OK");
    }

    static GameObject LoadBundle(string output, out string assetPath)
    {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var bundle = AssetBundle.LoadFromFile(Path.Combine(output, BundleName));
        if (!bundle) throw new BuildFailedException("Could not open the built bundle");
        assetPath = bundle.GetAllAssetNames().Single();
        if (assetPath != PrefabPath.ToLowerInvariant()) throw new BuildFailedException("Unexpected prefab bundle address");
        var prefab = bundle.LoadAsset<GameObject>(assetPath);
        if (!prefab) throw new BuildFailedException("Could not deserialize the packaged map prefab");
        return Object.Instantiate(prefab);
    }
}
