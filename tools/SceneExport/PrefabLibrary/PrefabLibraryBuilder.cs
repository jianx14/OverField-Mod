using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

internal sealed class PrefabLibraryImport : AssetPostprocessor
{
    private static readonly Dictionary<string, HashSet<string>> NormalMaps = new(StringComparer.OrdinalIgnoreCase);

    private void OnPreprocessModel()
    {
        if (!PrefabLibraryBuilder.IsNativeModel(assetPath)) return;
        var importer = (ModelImporter)assetImporter;
        // The extractor writes native Unity coordinates into an FBX with cm metadata.
        importer.useFileScale = false;
        importer.globalScale = 1f;
        importer.preserveHierarchy = true;
        importer.importCameras = false;
        importer.importLights = false;
    }

    private void OnPreprocessTexture()
    {
        if (!assetPath.StartsWith("Assets/ModelSources/", StringComparison.Ordinal)) return;
        string directory = Path.GetDirectoryName(assetPath);
        if (!NormalMaps.TryGetValue(directory, out var names))
        {
            names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var link in PrefabLibraryBuilder.ReadMaterials(directory))
            {
                if (!string.IsNullOrEmpty(link.normal)) names.Add(link.normal);
                else if (!string.IsNullOrEmpty(link.bump)) names.Add(link.bump);
            }
            NormalMaps.Add(directory, names);
        }
        if (names.Contains(Path.GetFileName(assetPath)))
            ((TextureImporter)assetImporter).textureType = TextureImporterType.NormalMap;
    }
}

public static class PrefabLibraryBuilder
{
    private const string Prefabs = "Assets/Prefabs";
    private const string Starter = "Assets/Scenes/空白搭建场景.unity";
    private const string Donor = "Assets/PrefabLibraryInput/ExportedScene.unity";
    private static readonly Dictionary<Mesh, string> MeshKeys = new();

    [Serializable] internal class MaterialLink { public string material, diffuse, normal, bump; }
    [Serializable] private class MaterialLinks { public MaterialLink[] materials; }
    [Serializable] private class ModelList { public ModelEntry[] models; }
    [Serializable] private class ModelEntry { public string model, group, category, name, source; }
    [Serializable] private class PrefabRecord { public string prefab, group, source; }
    [Serializable] private class PrefabList { public PrefabRecord[] prefabs; }

    internal static MaterialLink[] ReadMaterials(string directory)
    {
        var path = Path.Combine(directory, "material-links.json");
        return File.Exists(path) ? JsonUtility.FromJson<MaterialLinks>(File.ReadAllText(path)).materials : Array.Empty<MaterialLink>();
    }

    public static void BuildScenery() => Run(() =>
    {
        var scene = EditorSceneManager.OpenScene(Donor, OpenSceneMode.Single);
        var records = new List<PrefabRecord>();
        var seen = new HashSet<string>();
        var counts = new Dictionary<Transform, int>();
        foreach (var root in scene.GetRootGameObjects()) Count(root.transform, counts);
        foreach (var category in new[] { "建筑", "植被", "道路地面", "自然地貌", "街景道具" })
            Directory.CreateDirectory($"{Prefabs}/场景素材/{category}");
        AssetDatabase.Refresh();
        AssetDatabase.StartAssetEditing();
        try
        {
            foreach (var root in scene.GetRootGameObjects())
            {
                if (!root.name.StartsWith("233_") && !root.name.StartsWith("134_") &&
                    !root.name.StartsWith("265_") && !root.name.StartsWith("304_")) continue;
                foreach (Transform child in root.transform) Collect(child, 1, counts, seen, records);
            }
        }
        finally { AssetDatabase.StopAssetEditing(); }
        if (records.Count < 100) throw new InvalidDataException("Unexpected scenery coverage: " + records.Count);
        WriteIndex("scenery", records);
        CreateStarter();
        Debug.Log($"PREFAB_LIBRARY_SCENERY {records.Count}");
    });

    private static bool Geometry(Renderer renderer) => renderer != null && renderer.enabled &&
        renderer.shadowCastingMode != UnityEngine.Rendering.ShadowCastingMode.ShadowsOnly && MeshOf(renderer) != null;

    private static Mesh MeshOf(Renderer renderer) => renderer is SkinnedMeshRenderer skin ? skin.sharedMesh :
        renderer is MeshRenderer ? renderer.GetComponent<MeshFilter>()?.sharedMesh : null;

    private static int Count(Transform node, Dictionary<Transform, int> counts)
    {
        int count = node.GetComponents<Renderer>().Count(Geometry);
        foreach (Transform child in node) if (child.gameObject.activeSelf) count += Count(child, counts);
        counts[node] = count;
        return count;
    }

    private static void Collect(Transform node, int depth, Dictionary<Transform, int> counts,
        HashSet<string> seen, List<PrefabRecord> records)
    {
        if (!node.gameObject.activeSelf || !counts.TryGetValue(node, out int count) || count == 0) return;
        string name = node.name;
        bool grouping = name.StartsWith("---") || EqualsAny(name, "LODGroup", "ShadowsOnlyRoot", "group", "root") ||
            name.EndsWith("组", StringComparison.Ordinal);
        bool lod = node.GetComponent<LODGroup>() != null || FindLodLevels(node).Length > 1 ||
            node.Cast<Transform>().Any(child => child.name == "LODGroup" && FindLodLevels(child).Length > 1);
        bool building = ContainsAny(name, "building", "房屋", "建筑", "商店", "shop", "cafe");
        if (node.GetComponents<Renderer>().Any(Geometry) || lod && count <= 18 ||
            !grouping && (depth >= 2 && count <= 8 || building && count <= 36 || node.childCount == 1 && count <= 4))
        {
            SaveScenery(node, seen, records);
            return;
        }
        foreach (Transform child in node) Collect(child, depth + 1, counts, seen, records);
    }

    private static void SaveScenery(Transform source, HashSet<string> seen, List<PrefabRecord> records)
    {
        var renderers = source.GetComponentsInChildren<Renderer>().Where(Geometry).ToArray();
        if (renderers.Length == 0) return;
        var signature = new StringBuilder();
        var scale = source.lossyScale;
        AppendVector(signature, new Vector3(Mathf.Sign(scale.x), Mathf.Sign(scale.y), Mathf.Sign(scale.z)));
        foreach (var renderer in renderers)
        {
            signature.Append(MeshKey(MeshOf(renderer))).Append('|');
            foreach (var material in renderer.sharedMaterials) AddAssetKey(signature, material);
            var transform = renderer.transform;
            while (transform != source)
            {
                AppendVector(signature, transform.localPosition);
                AppendVector(signature, transform.localEulerAngles);
                AppendVector(signature, transform.localScale);
                transform = transform.parent;
            }
        }
        if (!seen.Add(signature.ToString())) return;

        string name = System.Text.RegularExpressions.Regex.Replace(source.name.Trim('-', ' '), @"(_\d+| \(\d+\))$", "");
        if (string.IsNullOrWhiteSpace(name) || EqualsAny(name, "LODGroup", "LOD", "Mesh")) name = MeshOf(renderers[0]).name;
        string category = Category(name, renderers);
        string path = $"{Prefabs}/场景素材/{category}/{SafeName(name)}_{records.Count + 1:D4}.prefab";
        var instance = Object.Instantiate(source.gameObject);
        instance.name = name;
        instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
        instance.transform.localScale = source.lossyScale;
        try
        {
            foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
            {
                renderer.lightmapIndex = -1;
                renderer.realtimeLightmapIndex = -1;
            }
            foreach (var component in instance.GetComponentsInChildren<Component>(true))
                if (component is MonoBehaviour || component is Camera || component is Light || component is AudioSource)
                    Object.DestroyImmediate(component);
            foreach (var transform in instance.GetComponentsInChildren<Transform>(true))
                GameObjectUtility.RemoveMonoBehavioursWithMissingScript(transform.gameObject);
            RestoreLods(instance.transform);
            Save(instance, path);
            records.Add(new PrefabRecord { prefab = path, group = "场景素材", source = HierarchyPath(source) });
        }
        finally { Object.DestroyImmediate(instance); }
    }

    private static Transform[] FindLodLevels(Transform node) => node.Cast<Transform>()
        .Where(t => t.name.Length == 4 && t.name.StartsWith("LOD", StringComparison.OrdinalIgnoreCase) && char.IsDigit(t.name[3]))
        .OrderBy(t => t.name).ToArray();

    private static void RestoreLods(Transform root)
    {
        foreach (var node in root.GetComponentsInChildren<Transform>())
        {
            if (node.TryGetComponent<LODGroup>(out _)) continue;
            var levels = FindLodLevels(node).Select(t => t.GetComponentsInChildren<Renderer>().Where(Geometry).ToArray())
                .Where(renderers => renderers.Length > 0).ToArray();
            if (levels.Length < 2) continue;
            var group = node.gameObject.AddComponent<LODGroup>();
            group.SetLODs(levels.Select((renderers, i) => new LOD(i == levels.Length - 1 ? 0f : 0.45f / (1 << i), renderers)).ToArray());
            group.RecalculateBounds();
        }
    }

    private static string MeshKey(Mesh mesh)
    {
        if (MeshKeys.TryGetValue(mesh, out var key)) return key;
        using var data = MeshUtility.AcquireReadOnlyMeshData(mesh);
        var item = data[0];
        var signature = new StringBuilder();
        foreach (var attribute in mesh.GetVertexAttributes()) signature.Append(attribute).Append('|');
        for (int stream = 0; stream < item.vertexBufferCount; stream++)
            signature.Append(Hash128.Compute(item.GetVertexData<byte>(stream))).Append('|');
        signature.Append(Hash128.Compute(item.GetIndexData<byte>())).Append('|');
        for (int submesh = 0; submesh < item.subMeshCount; submesh++)
        {
            var part = item.GetSubMesh(submesh);
            signature.Append(part.indexStart).Append(',').Append(part.indexCount).Append(',')
                .Append(part.baseVertex).Append(',').Append(part.topology).Append('|');
        }
        key = Hash128.Compute(signature.ToString()).ToString();
        MeshKeys.Add(mesh, key);
        return key;
    }

    private static string Category(string name, Renderer[] renderers)
    {
        string desc = name + " " + string.Join(" ", renderers.Select(r => MeshOf(r).name));
        if (ContainsAny(name, "building", "建筑", "房子", "房屋", "屋顶", "店铺", "shop", "crenel", "wall", "wall_")) return "建筑";
        if (ContainsAny(desc, "tree", "flower", "grass", "bush", "hedge", "frond", "leaf", "植物", "树", "草", "花丛", "灌木")) return "植被";
        if (ContainsAny(desc, "road", "ground", "floor", "terrain", "stairs", "路径", "道路", "地面", "草地", "台阶", "地形", "人行道")) return "道路地面";
        if (ContainsAny(desc, "water", "sea", "shore", "ocean", "rock", "cliff", "beach", "island", "海", "水", "岩石", "沙滩")) return "自然地貌";
        if (ContainsAny(desc, "building", "house", "window", "pillar", "bridge", "storefront", "建筑", "窗", "门", "桥", "墙")) return "建筑";
        return "街景道具";
    }

    public static void BuildModels() => Run(() =>
    {
        var input = JsonUtility.FromJson<ModelList>(File.ReadAllText("model-inventory.json"));
        var records = new List<PrefabRecord>();
        foreach (var entry in input.models)
        {
            string prefabPath = ModelPrefabPath(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(prefabPath));
            Directory.CreateDirectory(ModelMaterialDirectory(prefabPath));
        }
        AssetDatabase.Refresh();
        AssetDatabase.StartAssetEditing();
        try { GenerateModels(input, records); }
        finally { AssetDatabase.StopAssetEditing(); }
        WriteIndex("models", records);
        Debug.Log($"PREFAB_LIBRARY_MODELS {records.Count}");
    });

    [MenuItem("游戏地图/生成已导入的原版场景素材")]
    public static void BuildNativeModels()
    {
        try
        {
            const string inventoryPath = "native-model-inventory.json";
            if (!File.Exists(inventoryPath)) throw new FileNotFoundException("未找到原版场景素材导入清单", inventoryPath);
            var input = JsonUtility.FromJson<ModelList>(File.ReadAllText(inventoryPath));
            var records = new List<PrefabRecord>();
            foreach (var entry in input.models)
            {
                EnsureDirectory(ModelPrefabPath(entry));
                EnsureDirectory(ModelMaterialDirectory(ModelPrefabPath(entry)) + "/asset.mat");
            }
            var preview = EditorSceneManager.NewPreviewScene();
            try
            {
                GenerateModels(input, records, preview);
                AssetDatabase.SaveAssets();
                foreach (var record in records)
                {
                    var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(record.prefab);
                    if (prefab == null || !prefab.GetComponentsInChildren<Renderer>(true).Any(Geometry))
                        throw new InvalidDataException("原版素材预制体没有网格 " + record.prefab);
                }
                WriteIndex("native", records);
                Debug.Log($"PREFAB_LIBRARY_NATIVE {records.Count}");
            }
            finally { EditorSceneManager.ClosePreviewScene(preview); }
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            if (Application.isBatchMode) EditorApplication.Exit(1);
        }
    }

    private static string ModelPrefabPath(ModelEntry entry) => $"{Prefabs}/{entry.group}/{SafeName(entry.category)}/" +
        $"{SafeName(entry.name)}_{Path.GetFileName(Path.GetDirectoryName(entry.model))}.prefab";

    internal static bool IsNativeModel(string path) =>
        path.StartsWith("Assets/ModelSources/主题场景/", StringComparison.Ordinal) ||
        path.StartsWith("Assets/ModelSources/野外场景道具/", StringComparison.Ordinal);

    private static string ModelMaterialDirectory(string prefabPath) =>
        prefabPath.Substring(0, prefabPath.Length - ".prefab".Length).Replace(Prefabs + "/", "Assets/Materials/");

    private static void GenerateModels(ModelList input, List<PrefabRecord> records, Scene destination = default)
    {
        foreach (var entry in input.models)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(entry.model);
            if (model == null) throw new FileNotFoundException("Model import failed", entry.model);
            var directory = Path.GetDirectoryName(entry.model).Replace('\\', '/');
            string prefabPath = ModelPrefabPath(entry);
            var instance = (GameObject)(destination.IsValid() ? PrefabUtility.InstantiatePrefab(model, destination) :
                PrefabUtility.InstantiatePrefab(model));
            try
            {
                PrefabUtility.UnpackPrefabInstance(instance, PrefabUnpackMode.Completely, InteractionMode.AutomatedAction);
                var root = instance.transform;
                if (IsNativeModel(entry.model))
                {
                    // PreserveHierarchy adds an FBX wrapper above the original GameObject.
                    // Only the original GameObject's authored root pose is replaced in the game.
                    if (root.childCount != 1 || root.GetComponents<Component>().Length != 1)
                        throw new InvalidDataException("Expected one original root below the FBX wrapper: " + entry.model);
                    root = root.GetChild(0);
                    root.localRotation = Quaternion.identity;
                    root.localScale = Vector3.one;
                }
                root.name = entry.name;
                root.localPosition = Vector3.zero;
                ApplyMaterials(root.gameObject, directory, prefabPath, ReadMaterials(directory));
                Save(root.gameObject, prefabPath);
                records.Add(new PrefabRecord { prefab = prefabPath, group = entry.group, source = entry.source });
            }
            finally { Object.DestroyImmediate(instance); }
            if (records.Count % 100 == 0) Debug.Log($"PREFAB_LIBRARY_MODELS_PROGRESS {records.Count}/{input.models.Length}");
        }
    }

    private static void ApplyMaterials(GameObject instance, string sourceDir, string prefabPath, MaterialLink[] links)
    {
        var replacements = new Dictionary<Material, Material>();
        foreach (var renderer in instance.GetComponentsInChildren<Renderer>(true))
        {
            var slots = renderer.sharedMaterials;
            for (int slot = 0; slot < slots.Length; slot++)
            {
                var original = slots[slot];
                if (original == null) continue;
                if (!replacements.TryGetValue(original, out var material))
                {
                    string materialDir = ModelMaterialDirectory(prefabPath);
                    string assetPath = $"{materialDir}/{replacements.Count:D2}_{SafeName(original.name)}.mat";
                    var link = links.FirstOrDefault(item => item.material == original.name);
                    var main = LoadTexture(sourceDir, link?.diffuse) ?? original.mainTexture;
                    var normal = LoadTexture(sourceDir, string.IsNullOrEmpty(link?.normal) ? link?.bump : link.normal);
                    material = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
                    if (material == null)
                    {
                        material = new Material(Shader.Find("Standard")) { name = original.name };
                        AssetDatabase.CreateAsset(material, assetPath);
                    }
                    material.color = original.HasProperty("_Color") ? original.color : Color.white;
                    material.mainTexture = main;
                    material.SetFloat("_Glossiness", 0.2f);
                    if (normal != null)
                    {
                        material.SetTexture("_BumpMap", normal);
                        material.EnableKeyword("_NORMALMAP");
                    }
                    bool leaves = ContainsAny(original.name + " " + main?.name, "leaf", "leaves", "foliage", "grass", "树叶", "枝叶");
                    if (leaves && main != null)
                    {
                        material.SetFloat("_Mode", 1);
                        material.SetFloat("_Cutoff", 0.45f);
                        material.SetOverrideTag("RenderType", "TransparentCutout");
                        material.EnableKeyword("_ALPHATEST_ON");
                        material.renderQueue = (int)UnityEngine.Rendering.RenderQueue.AlphaTest;
                    }
                    EditorUtility.SetDirty(material);
                    replacements.Add(original, material);
                }
                slots[slot] = material;
            }
            renderer.sharedMaterials = slots;
        }
    }

    private static Texture2D LoadTexture(string dir, string name) => string.IsNullOrEmpty(name) ? null :
        AssetDatabase.LoadAssetAtPath<Texture2D>(dir + "/" + name);

    private static void Save(GameObject instance, string path)
    {
        PrefabUtility.SaveAsPrefabAsset(instance, path, out bool saved);
        if (!saved) throw new IOException("Prefab save failed: " + path);
    }

    private static void EnsureDirectory(string path)
    {
        var directory = Path.GetDirectoryName(path).Replace('\\', '/');
        if (AssetDatabase.IsValidFolder(directory)) return;
        EnsureDirectory(directory);
        if (string.IsNullOrEmpty(AssetDatabase.CreateFolder(Path.GetDirectoryName(directory).Replace('\\', '/'), Path.GetFileName(directory))))
            throw new IOException("Unable to create asset directory " + directory);
    }

    private static void CreateStarter()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        EnsureDirectory(Starter);
        if (!EditorSceneManager.SaveScene(scene, Starter)) throw new IOException("Failed to save the starter scene");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(Starter, true) };
    }

    public static void Validate() => Run(() =>
    {
        var records = new[] { "scenery", "models" }.SelectMany(group =>
            JsonUtility.FromJson<PrefabList>(File.ReadAllText(group + "-prefabs.json")).prefabs).ToArray();
        var scene = EditorSceneManager.OpenScene(Starter, OpenSceneMode.Single);
        if (scene.rootCount != 0) throw new InvalidDataException("Starter scene is not empty");
        var scenePaths = AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }).Select(AssetDatabase.GUIDToAssetPath).ToArray();
        if (scenePaths.Length != 1 || scenePaths[0] != Starter) throw new InvalidDataException("Unexpected scenes: " + string.Join(", ", scenePaths));
        var onDisk = AssetDatabase.FindAssets("t:Prefab", new[] { Prefabs }).Select(AssetDatabase.GUIDToAssetPath).ToHashSet();
        if (records.Length != onDisk.Count || !onDisk.SetEquals(records.Select(x => x.prefab))) throw new InvalidDataException("Prefab inventory mismatch");
        var issues = new List<string>();
        var textured = new Dictionary<string, int>();
        foreach (var record in records)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(record.prefab);
            var renderers = prefab.GetComponentsInChildren<Renderer>(true);
            if (!renderers.Any(Geometry)) issues.Add("No visible mesh " + record.prefab);
            foreach (var renderer in renderers.Where(Geometry))
            {
                if (!EditorUtility.IsPersistent(MeshOf(renderer))) issues.Add("Transient mesh " + record.prefab + " / " + renderer.name);
                if (renderer.sharedMaterials.Any(m => m == null || m.shader == null || m.shader.name == "Hidden/InternalErrorShader"))
                    issues.Add("Missing material or shader " + record.prefab + " / " + renderer.name);
                foreach (var material in renderer.sharedMaterials.Where(m => m != null && m.shader != null))
                {
                    if (!EditorUtility.IsPersistent(material)) issues.Add("Transient material " + record.prefab + " / " + material.name);
                    foreach (var property in material.GetTexturePropertyNames())
                    {
                        var texture = material.GetTexture(property);
                        if (texture != null && !EditorUtility.IsPersistent(texture))
                            issues.Add("Transient texture " + record.prefab + " / " + material.name + " / " + property);
                    }
                }
            }
            if (prefab.GetComponentsInChildren<Transform>(true).Any(t => GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(t.gameObject) != 0))
                issues.Add("Missing script " + record.prefab);
            if (renderers.SelectMany(r => r.sharedMaterials).Any(m => m != null && m.mainTexture != null))
                textured[record.group] = textured.GetValueOrDefault(record.group) + 1;
        }
        foreach (var group in records.GroupBy(r => r.group))
        {
            var sample = group.FirstOrDefault(r => AssetDatabase.LoadAssetAtPath<GameObject>(r.prefab)
                .GetComponentsInChildren<Renderer>(true).Any(x => x.sharedMaterials.Any(m => m != null && m.mainTexture != null)));
            if (sample == null) throw new InvalidDataException("No textured sample: " + group.Key);
            var instance = PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(sample.prefab), scene);
            if (instance == null) throw new InvalidDataException("Unable to instantiate " + sample.prefab);
            Object.DestroyImmediate(instance);
            Debug.Log($"PREFAB_LIBRARY_GROUP {group.Key}: {group.Count()} prefabs, {textured.GetValueOrDefault(group.Key)} with base textures");
        }
        File.WriteAllLines("validation-issues.txt", issues, Encoding.UTF8);
        if (issues.Count != 0) throw new InvalidDataException($"{issues.Count} prefab issues (validation-issues.txt)");
        Debug.Log($"PREFAB_LIBRARY_VALIDATED {records.Length}");
    });

    private static void WriteIndex(string key, List<PrefabRecord> records) => File.WriteAllText(key + "-prefabs.json",
        JsonUtility.ToJson(new PrefabList { prefabs = records.ToArray() }, true), Encoding.UTF8);

    private static string HierarchyPath(Transform t) => t.parent == null ? t.name : HierarchyPath(t.parent) + "/" + t.name;

    private static string SafeName(string name)
    {
        foreach (char invalid in Path.GetInvalidFileNameChars()) name = name.Replace(invalid, '_');
        name = name.Trim(' ', '.');
        if (string.IsNullOrWhiteSpace(name)) return "未命名";
        return name.Length > 70 ? name.Substring(0, 70) : name;
    }

    private static bool EqualsAny(string value, params string[] options) => options.Any(option => value.Equals(option, StringComparison.OrdinalIgnoreCase));
    private static bool ContainsAny(string value, params string[] options) => options.Any(option => value.IndexOf(option, StringComparison.OrdinalIgnoreCase) >= 0);

    private static void AddAssetKey(StringBuilder signature, Object asset)
    {
        if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long id))
            signature.Append(guid).Append(':').Append(id).Append('|');
        else signature.Append(asset == null ? "null" : asset.name).Append('|');
    }

    private static void AppendVector(StringBuilder signature, Vector3 v)
    {
        for (int i = 0; i < 3; i++) signature.Append(Math.Round(v[i], 4).ToString(CultureInfo.InvariantCulture)).Append(',');
    }

    private static void Run(Action action)
    {
        try { action(); AssetDatabase.SaveAssets(); Debug.Log("PREFAB_LIBRARY_OK"); }
        catch (Exception exception) { Debug.LogException(exception); EditorApplication.Exit(1); }
    }
}
