using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

internal static class GameMapLayoutExport
{
    private const string SpawnPath = "Anchors/PlayerSpawn";
    private const string BindingsFilter = "Assets/Editor";
    private const int MaxPlacements = 10000;
    private static readonly string[] OriginalGeometryRoots =
    {
        "/-------------------------------------------背景",
        "/-------------------------------------------场景",
        "/活动家具",
        "/-------------------------------------------海面"
    };

    [Serializable] internal sealed class Source
    {
        public string kind;
        public string key;
        public string package;
        public string[] path;
    }

    [Serializable] private sealed class Binding
    {
        public string prefab;
        public string guid;
        public Source source;
        public float previewUnitsPerGameUnit = 1f;
    }

    [Serializable] private sealed class Catalog { public Binding[] bindings; }

    [Serializable] internal sealed class Placement
    {
        public string name;
        public Source source;
        public Vector3 position;
        public Quaternion rotation;
        public Vector3 scale;
        public bool meshColliders;
    }

    [Serializable] internal sealed class Anchor
    {
        public string name;
        public Vector3 position;
        public Quaternion rotation;
    }

    [Serializable] internal sealed class Layout
    {
        public int schemaVersion = 1;
        public Placement[] objects;
        public Anchor[] anchors;
    }

    [Serializable] private sealed class Manifest
    {
        public string map_id;
        public string version;
        public string target_scene = "Home_Day_001_Modify";
        public string layout_file;
        public string player_spawn = SpawnPath;
        public bool spawn_on_load;
        public List<string> blocked_terrain_names = new();
    }

    [MenuItem("游戏地图/检查当前场景")]
    private static void CheckMenu() => RunMenu(() =>
    {
        var layout = Capture(SceneManager.GetActiveScene());
        EditorUtility.DisplayDialog("游戏地图", $"可导出 {layout.objects.Length} 个物件，{layout.anchors.Length} 个锚点。", "确定");
    });

    [MenuItem("游戏地图/导出布局和游戏清单…")]
    private static void ExportMenu() => RunMenu(Export);

    private static void Export()
    {
        var scene = SceneManager.GetActiveScene();
        var layout = Capture(scene);
        int mode = EditorUtility.DisplayDialogComplex("选择地图加载方式",
            "叠加会保留原花园。替换会隐藏原花园的背景、场景、活动家具和海面，保留游戏照明和 NPC。",
            "叠加到原花园", "取消", "替换原场景几何");
        if (mode == 1) return;
        string path = EditorUtility.OpenFolderPanel("选择一个地图导出目录", Path.GetDirectoryName(Application.dataPath), "");
        if (string.IsNullOrEmpty(path)) return;
        string manifestPath = Path.Combine(path, "manifest.json");
        if (File.Exists(manifestPath) && !EditorUtility.DisplayDialog("覆盖地图清单？", manifestPath, "覆盖", "取消")) return;
        string mapName = string.IsNullOrWhiteSpace(scene.name) ? "UnityLayout" : scene.name;
        string fileName = $"layout-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N").Substring(0, 8)}.json";
        WriteLayout(path, fileName, mapName, layout, mode == 2);
        Debug.Log($"已导出 {layout.objects.Length} 个原版资源物件到 {path}");
        EditorUtility.RevealInFinder(manifestPath);
    }

    [MenuItem("游戏地图/添加玩家出生点")]
    private static void CreateSpawn() => RunMenu(() =>
    {
        var scene = SceneManager.GetActiveScene();
        var roots = scene.GetRootGameObjects().Where(root => root.name == "Anchors").ToArray();
        if (roots.Length > 1) throw new InvalidOperationException("场景中有多个名为 Anchors 的根对象。");
        var anchors = roots.FirstOrDefault();
        if (anchors == null)
        {
            anchors = new GameObject("Anchors");
            Undo.RegisterCreatedObjectUndo(anchors, "添加地图锚点组");
        }
        var existing = anchors.transform.Find("PlayerSpawn");
        if (existing != null) { Selection.activeGameObject = existing.gameObject; return; }
        var spawn = new GameObject("PlayerSpawn");
        Undo.RegisterCreatedObjectUndo(spawn, "添加地图玩家出生点");
        Undo.SetTransformParent(spawn.transform, anchors.transform, "设置出生点父物件");
        if (SceneView.lastActiveSceneView != null) spawn.transform.position = SceneView.lastActiveSceneView.pivot;
        Selection.activeGameObject = spawn;
    });

    private static void RunMenu(Action work)
    {
        try { work(); }
        catch (Exception error)
        {
            Debug.LogError(error.Message);
            EditorUtility.DisplayDialog("游戏地图", error.Message, "确定");
        }
    }

    internal static Layout Capture(Scene scene)
    {
        if (!scene.IsValid() || !scene.isLoaded) throw new InvalidOperationException("请先打开要导出的场景。");
        var bindings = LoadBindings();
        var layout = new List<Placement>();
        var anchors = new List<Anchor>();
        var issues = new List<string>();
        foreach (var root in scene.GetRootGameObjects())
        {
            if (root.name == "Anchors" && root.activeInHierarchy && !PrefabUtility.IsAnyPrefabInstanceRoot(root))
            {
                foreach (Transform anchor in root.transform)
                {
                    if (!anchor.gameObject.activeInHierarchy) continue;
                    if (anchor.childCount != 0 || string.IsNullOrWhiteSpace(anchor.name) || anchor.name.Contains('/') ||
                        anchor.GetComponents<Component>().Length != 1 || !Finite(anchor.position) || !Finite(anchor.rotation))
                        issues.Add($"Anchors/{anchor.name} 应为单一空对象，名称不能包含斜杠。");
                    else anchors.Add(new Anchor { name = "Anchors/" + anchor.name, position = anchor.position, rotation = anchor.rotation });
                }
            }
            else Visit(root.transform, bindings, layout, issues);
        }
        if (anchors.Select(a => a.name).Distinct(StringComparer.Ordinal).Count() != anchors.Count)
            issues.Add("锚点名称重复。");
        if (anchors.Count != 0 && layout.Any(item => item.name == "Anchors"))
            issues.Add("预制体名称与 Anchors 锚点组重复，请重命名预制体实例。");
        if (issues.Count > 0)
            throw new InvalidOperationException($"发现 {issues.Count} 项无法导出的内容。\n" + string.Join("\n", issues.Take(16)));
        if (layout.Count == 0) throw new InvalidOperationException("场景中还没有可导出的原版资源预制体。");
        if (layout.Count > MaxPlacements) throw new InvalidOperationException($"场景超过 {MaxPlacements} 个地图物件。");
        return new Layout { objects = layout.ToArray(), anchors = anchors.ToArray() };
    }

    private static Dictionary<string, Binding> LoadBindings()
    {
        var bindings = new Dictionary<string, Binding>(StringComparer.Ordinal);
        foreach (string guid in AssetDatabase.FindAssets("MapLayoutBindings t:TextAsset", new[] { BindingsFilter }))
        {
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!Path.GetFileName(path).StartsWith("MapLayoutBindings", StringComparison.Ordinal) || !path.EndsWith(".json")) continue;
            var catalog = JsonUtility.FromJson<Catalog>(AssetDatabase.LoadAssetAtPath<TextAsset>(path).text);
            foreach (var row in catalog.bindings ?? Array.Empty<Binding>())
            {
                if (row.source == null || (row.source.kind != "scene" && row.source.kind != "prefab"))
                    throw new InvalidDataException("无效的原版资源映射 " + row.prefab);
                if (!float.IsFinite(row.previewUnitsPerGameUnit) || row.previewUnitsPerGameUnit <= 0f)
                    throw new InvalidDataException("无效的预览单位比例 " + row.prefab);
                string assetGuid = string.IsNullOrEmpty(row.guid) ? AssetDatabase.AssetPathToGUID(row.prefab) : row.guid;
                if (string.IsNullOrEmpty(assetGuid) || string.IsNullOrEmpty(AssetDatabase.GUIDToAssetPath(assetGuid))) continue;
                if (!bindings.TryAdd(assetGuid, row)) throw new InvalidDataException("原版资源映射重复 " + row.prefab);
            }
        }
        if (bindings.Count == 0) throw new InvalidDataException("没有找到游戏原版资源映射，请等 Unity 完成资源导入。");
        return bindings;
    }

    private static void Visit(Transform node, Dictionary<string, Binding> bindings, List<Placement> layout, List<string> issues)
    {
        var obj = node.gameObject;
        if (!obj.activeInHierarchy || obj.CompareTag("EditorOnly")) return;
        if (PrefabUtility.IsAnyPrefabInstanceRoot(obj))
        {
            string assetPath = PrefabUtility.GetPrefabAssetPathOfNearestInstanceRoot(obj);
            if (string.IsNullOrEmpty(assetPath) || !bindings.TryGetValue(AssetDatabase.AssetPathToGUID(assetPath), out var binding))
                issues.Add($"{HierarchyPath(node)} 没有可验证的游戏资源映射。");
            else if (HasOverrides(obj))
                issues.Add($"{HierarchyPath(node)} 修改了预制体内部内容。游戏布局只支持根对象的位置、旋转、缩放和名称。");
            else if (TryWorldPose(node.localToWorldMatrix, out var position, out var rotation, out var scale))
                layout.Add(new Placement { name = obj.name, source = binding.source, position = position, rotation = rotation,
                    scale = scale * binding.previewUnitsPerGameUnit });
            else
                issues.Add($"{HierarchyPath(node)} 的缩放或父级变换无法表示为独立对象的 TRS。检查零缩放或带旋转的非均匀父级缩放。");
            return;
        }
        if (obj.GetComponent<Renderer>() != null || obj.GetComponent<Collider>() != null || obj.GetComponent<Terrain>() != null ||
            obj.GetComponent<AudioSource>() != null || obj.GetComponent<Canvas>() != null)
            issues.Add($"{HierarchyPath(node)} 应使用已映射的游戏预制体。编辑器参考对象可以设为 EditorOnly 标签。");
        foreach (Transform child in node) Visit(child, bindings, layout, issues);
    }

    private static bool HasOverrides(GameObject root)
    {
        if (PrefabUtility.GetAddedGameObjects(root).Count != 0 || PrefabUtility.GetAddedComponents(root).Count != 0 ||
            PrefabUtility.GetRemovedGameObjects(root).Count != 0 || PrefabUtility.GetRemovedComponents(root).Count != 0)
            return true;
        var original = PrefabUtility.GetCorrespondingObjectFromSource(root);
        if (original == null) return true;
        return (PrefabUtility.GetPropertyModifications(root) ?? Array.Empty<PropertyModification>()).Any(mod =>
        {
            if (mod.target == null) return false;
            if (mod.target == original) return mod.propertyPath != "m_Name";
            if (mod.target != original.transform) return true;
            string key = mod.propertyPath;
            return !(key.StartsWith("m_LocalPosition.", StringComparison.Ordinal) || key.StartsWith("m_LocalRotation.", StringComparison.Ordinal) ||
                key.StartsWith("m_LocalScale.", StringComparison.Ordinal) || key.StartsWith("m_LocalEulerAnglesHint.", StringComparison.Ordinal) ||
                key == "m_RootOrder" || key == "m_Father");
        });
    }

    internal static bool TryWorldPose(Matrix4x4 matrix, out Vector3 position, out Quaternion rotation, out Vector3 scale)
    {
        position = matrix.GetColumn(3);
        rotation = Quaternion.identity;
        Vector3 x = matrix.GetColumn(0), y = matrix.GetColumn(1), z = matrix.GetColumn(2);
        scale = new Vector3(x.magnitude, y.magnitude, z.magnitude);
        if (!Finite(position) || !Finite(scale) || Mathf.Min(scale.x, scale.y, scale.z) < 1e-5f) return false;
        x /= scale.x;
        y /= scale.y;
        z /= scale.z;
        const float tolerance = 2e-4f;
        if (Mathf.Abs(Vector3.Dot(x, y)) > tolerance || Mathf.Abs(Vector3.Dot(x, z)) > tolerance ||
            Mathf.Abs(Vector3.Dot(y, z)) > tolerance) return false;
        if (Vector3.Dot(Vector3.Cross(x, y), z) < 0f) scale.x = -scale.x;
        rotation = Quaternion.LookRotation(z, y);
        return Finite(rotation);
    }

    private static bool Finite(Vector3 v) => float.IsFinite(v.x) && float.IsFinite(v.y) && float.IsFinite(v.z);
    private static bool Finite(Quaternion q) => float.IsFinite(q.x) && float.IsFinite(q.y) && float.IsFinite(q.z) && float.IsFinite(q.w);
    private static string HierarchyPath(Transform node) => node.parent == null ? node.name : HierarchyPath(node.parent) + "/" + node.name;

    internal static void WriteLayout(string dir, string fileName, string mapName, Layout layout, bool replaceOriginalGeometry = false)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), JsonUtility.ToJson(layout, true), new UTF8Encoding(false));
        var manifest = new Manifest { map_id = mapName, version = DateTime.UtcNow.ToString("yyyyMMdd.HHmmss"),
            layout_file = fileName, spawn_on_load = layout.anchors.Any(a => a.name == SpawnPath) };
        if (replaceOriginalGeometry) manifest.blocked_terrain_names.AddRange(OriginalGeometryRoots);
        string path = Path.Combine(dir, "manifest.json");
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonUtility.ToJson(manifest, true), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null);
            else File.Move(temp, path);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
