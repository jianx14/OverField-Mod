using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// Run the synthetic test in a disposable project. The original-source test uses a preview scene.
public static class GameMapLayoutSmoke
{
    public static void WritePreviewMeshSizes()
    {
        using var report = new StreamWriter("LayoutTest/preview-mesh-sizes.tsv", false);
        Write("scene", "Assets/Prefabs/场景素材/建筑/BuildingBlockCube_Black_1184.prefab");
        Write("furniture", "Assets/Prefabs/家具/10_栗木树屋/deng_0008.prefab");
        Write("mine", "Assets/Prefabs/野外场景道具/挖矿/新挖矿-普通_0002ca5ca48bf62c.prefab");

        void Write(string group, string assetPath)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(assetPath);
            var meshes = prefab.GetComponentsInChildren<MeshFilter>(true).Select(filter => filter.sharedMesh)
                .Concat(prefab.GetComponentsInChildren<SkinnedMeshRenderer>(true).Select(renderer => renderer.sharedMesh));
            foreach (var mesh in meshes.Where(mesh => mesh != null))
            {
                Vector3 size = mesh.bounds.size;
                report.WriteLine(FormattableString.Invariant($"{group}\t{mesh.name}\t{mesh.vertexCount}\t{size.x:R}\t{size.y:R}\t{size.z:R}"));
            }
            foreach (var child in prefab.GetComponentsInChildren<Transform>(true))
                Debug.Log($"PREVIEW_POSE {group} {child.name} {child.localPosition:F6} {child.localRotation.eulerAngles:F5} {child.localScale:F6}");
        }
    }

    public static void Run()
    {
        const string prefabPath = "Assets/Model.prefab";
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var mesh = GameObject.CreatePrimitive(PrimitiveType.Cube);
        var prefab = PrefabUtility.SaveAsPrefabAsset(mesh, prefabPath);
        UnityEngine.Object.DestroyImmediate(mesh);
        File.WriteAllText("Assets/Editor/MapLayoutBindingsSmoke.json", "{\"bindings\":[{\"prefab\":\"Assets/Model.prefab\",\"source\":{\"kind\":\"prefab\",\"key\":\"Assets/Test.prefab\",\"package\":\"DefaultPackage\"}}]}");
        AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        var group = new GameObject("Placement group").transform;
        group.SetPositionAndRotation(new Vector3(2f, 3f, -4f), Quaternion.Euler(8f, 35f, 19f));
        group.localScale = new Vector3(1.4f, 1.4f, 1.4f);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        instance.name = "Designer's instance";
        instance.transform.SetParent(group, false);
        instance.transform.localPosition = new Vector3(-6, 0, 8);
        instance.transform.localRotation = Quaternion.Euler(21, 63, 10);
        instance.transform.localScale = new Vector3(1.5f, -2f, 0.7f);

        var anchors = new GameObject("Anchors").transform;
        var spawn = new GameObject("PlayerSpawn").transform;
        spawn.SetParent(anchors, false);
        spawn.SetPositionAndRotation(new Vector3(2, 3, 4), Quaternion.Euler(0, 123, 0));

        var layout = GameMapLayoutExport.Capture(scene);
        if (layout.objects.Length != 1 || layout.anchors.Length != 1 || layout.objects[0].name != instance.name)
            throw new InvalidOperationException("Placement or anchor missing");
        var placement = layout.objects[0];
        var result = Matrix4x4.TRS(placement.position, placement.rotation, placement.scale);
        var expected = instance.transform.localToWorldMatrix;
        for (int i = 0; i < 16; i++)
            if (Mathf.Abs(result[i] - expected[i]) > 1e-4f) throw new InvalidOperationException("World matrix mismatch");

        Directory.CreateDirectory("LayoutTest");
        GameMapLayoutExport.WriteLayout("LayoutTest", "layout.json", "Smoke", layout);

        group.localScale = new Vector3(1, 2, 3);
        MustReject(scene, "TRS");
        group.localScale = Vector3.one;
        instance.AddComponent<AudioSource>();
        MustReject(scene, "内部内容");
        Debug.Log("GAME_MAP_LAYOUT_SMOKE_OK");
    }

    public static void BuildAndRunWithOriginalSources()
    {
        PrefabLibraryBuilder.BuildNativeModels();
        RunWithOriginalSources();
    }

    public static void RunWithOriginalSources()
    {
        const string scenePath = "Assets/Prefabs/场景素材/建筑/BuildingBlockCube_Black_1184.prefab";
        const string minePath = "Assets/Prefabs/野外场景道具/挖矿/新挖矿-普通_0002ca5ca48bf62c.prefab";
        const string mineModel = "Assets/ModelSources/野外场景道具/0002ca5ca48bf62c/preview.fbx";
        const string sakuraPath = "Assets/ModelSources/主题场景/901a969280b77717/preview.fbx";
        var preview = EditorSceneManager.NewPreviewScene();
        try
        {
            var existing = Place(scenePath, preview, new(-17, 13, 53), 20, new(2, 1, -1));
            var mine = Place(minePath, preview, new(-15, 13, 53), 123, new(1.5f, 0.7f, 2));
            var sakura = AssetDatabase.LoadAssetAtPath<GameObject>(sakuraPath);
            if (sakura == null || sakura.GetComponentsInChildren<MeshFilter>(true).Length < 20)
                throw new InvalidDataException("Sakura stage import lost meshes");
            var mineSource = AssetDatabase.LoadAssetAtPath<GameObject>(mineModel);
            var sourceOrigin = mineSource.transform.GetChild(0).localPosition;
            if ((sourceOrigin - new Vector3(-0.53f, 0.91502523f, 50.14f)).sqrMagnitude > 0.001f)
                throw new InvalidDataException("Unexpected model source units or handedness: " + sourceOrigin.ToString("F6"));
            var minePrefab = AssetDatabase.LoadAssetAtPath<GameObject>(minePath).transform;
            if (minePrefab.localPosition != Vector3.zero || minePrefab.localRotation != Quaternion.identity || minePrefab.localScale != Vector3.one)
                throw new InvalidDataException("Placed preview root is not normalized");

            var layout = GameMapLayoutExport.Capture(preview);
            if (layout.objects.Length != 2 || layout.anchors.Length != 0)
                throw new InvalidDataException("Original source placements missing");
            var scene = layout.objects.Single(row => row.source.kind == "scene");
            var prefab = layout.objects.Single(row => row.source.kind == "prefab");
            if (!scene.source.path.SequenceEqual(new[] { "活动家具", "BuildingBlockCube_Black_27479473490231828" }) ||
                prefab.source.key != "Assets/ResBundle/Life/采集物/挖矿/新挖矿-普通.prefab" || prefab.source.package != "DefaultPackage")
                throw new InvalidDataException("Original source identity mismatch");
            CheckWorldPose(existing, scene, 0.01f);
            CheckWorldPose(mine, prefab);
            GameMapLayoutExport.WriteLayout("LayoutTest/Overlay", "layout.json", "LayoutIntegration", layout);
            GameMapLayoutExport.WriteLayout("LayoutTest/Replace", "layout.json", "LayoutIntegration", layout, true);
            Debug.Log("GAME_MAP_LAYOUT_ORIGINAL_SOURCES_OK");
        }
        finally { EditorSceneManager.ClosePreviewScene(preview); }
    }

    private static GameObject Place(string path, UnityEngine.SceneManagement.Scene scene, Vector3 position, float yaw, Vector3 scale)
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
        if (prefab == null) throw new FileNotFoundException("Missing test prefab", path);
        var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
        instance.transform.SetPositionAndRotation(position, Quaternion.Euler(0f, yaw, 0f));
        instance.transform.localScale = scale;
        return instance;
    }

    private static void CheckWorldPose(GameObject instance, GameMapLayoutExport.Placement row, float previewUnitsPerGameUnit = 1f)
    {
        var actual = Matrix4x4.TRS(row.position, row.rotation, row.scale / previewUnitsPerGameUnit);
        var expected = instance.transform.localToWorldMatrix;
        for (var i = 0; i < 16; i++)
            if (Mathf.Abs(actual[i] - expected[i]) > 1e-4f) throw new InvalidDataException("World placement matrix mismatch");
    }

    private static void MustReject(UnityEngine.SceneManagement.Scene scene, string expected)
    {
        try { GameMapLayoutExport.Capture(scene); }
        catch (InvalidOperationException error) when (error.Message.Contains(expected)) { return; }
        throw new InvalidOperationException("Expected validation failure: " + expected);
    }
}
