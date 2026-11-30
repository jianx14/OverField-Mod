#if UNITY_EDITOR
// Unity 2021.3.45f2c1. Copy this file to Assets/Editor only when ready to use it.
// No automatic import/build on script load: only an explicit build.request triggers a build.
// CLI (close this project's GUI first): -batchmode -quit -projectPath <project>
//   -executeMethod CoastalCity.Editor.BuildCoastalCity.Build -coastalSourceRoot <mod>
// GUI: Tools/Coastal City/Prepare Prefab or Build Bundle.
// One-shot GUI request: Assets/CoastalCity/build.request containing
// {"sourceRoot":"C:/Users/86156/Desktop/工具/mod"}
// FBX must be pre-grouped in Blender: COL_/DEC_ + material + spatial tile.
// AxisProbe_x/y/z empties at Blender (1,0,0)/(0,1,0)/(0,0,1) are required.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.Rendering;

namespace CoastalCity.Editor
{
    [InitializeOnLoad]
    public static class BuildCoastalCity
    {
        const string ModelPath = "Assets/CoastalCity/CoastalCity.fbx";
        const string PrefabPath = "Assets/CoastalCity/CoastalCity.prefab";
        const string MaterialFolder = "Assets/CoastalCity/Materials";
        const string RequestPath = "Assets/CoastalCity/build.request";
        const string BundleName = "coastal_city";
        const string DefaultSourceRoot = @"C:\Users\86156\Desktop\工具\mod";
        static readonly string[] RequiredAnchors = { "PlayerSpawn", "Cafe_Aya", "Cafe_Azusa",
            "Grocery_Shelly", "Clothing_Richard", "Jewelry_Yuyue", "Seaside_Changtaishi" };
        static bool busy;
        static double nextCheck;
        [Serializable] class Request { public string sourceRoot; }
        [Serializable] class Layout { public Anchor[] anchors; }
        [Serializable] class Anchor { public string name; public Vector3 position; }

        static BuildCoastalCity() { EditorApplication.update += CheckRequest; }

        static string ProjectRoot { get { return Path.GetFullPath(Path.Combine(Application.dataPath, "..")); } }
        static string AbsoluteAsset(string assetPath) { return Path.GetFullPath(Path.Combine(ProjectRoot, assetPath)); }
        static string SourceRoot()
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length; ++i)
                if (args[i] == "-coastalSourceRoot" && i + 1 < args.Length) return Path.GetFullPath(args[i + 1]);
            return DefaultSourceRoot;
        }

        static void CheckRequest()
        {
            if (busy || EditorApplication.isCompiling || EditorApplication.isUpdating ||
                EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.timeSinceStartup < nextCheck) return;
            nextCheck = EditorApplication.timeSinceStartup + 2;
            string absolute = AbsoluteAsset(RequestPath);
            if (!File.Exists(absolute)) return;
            // Validate the exact absolute deletion target before consuming this one-shot request.
            string expected = Path.GetFullPath(Path.Combine(Application.dataPath, "CoastalCity", "build.request"));
            if (!String.Equals(absolute, expected, StringComparison.OrdinalIgnoreCase))
            { Debug.LogError("COASTAL_REQUEST_PATH_REJECTED=" + absolute); return; }
            busy = true;
            try
            {
                string text = File.ReadAllText(absolute);
                File.Delete(absolute); // Consume even malformed requests; never retry in an update loop.
                var request = JsonUtility.FromJson<Request>(text);
                if (request == null || String.IsNullOrWhiteSpace(request.sourceRoot))
                    throw new BuildFailedException("build.request requires a sourceRoot field.");
                BuildFrom(Path.GetFullPath(request.sourceRoot));
            }
            catch (Exception e) { Debug.LogException(e); Debug.LogError("COASTAL_BUILD_FAILED (request consumed)"); }
            finally { busy = false; }
        }

        [MenuItem("Tools/Coastal City/Prepare Prefab")]
        public static void PreparePrefab() { PrepareFrom(SourceRoot()); }

        [MenuItem("Tools/Coastal City/Build Bundle")]
        public static void Build() { BuildFrom(SourceRoot()); }

        static void CheckEditor()
        {
            if (!Application.unityVersion.StartsWith("2021.3.45f2", StringComparison.Ordinal))
                throw new BuildFailedException("Use game-compatible Unity 2021.3.45f2c1; actual=" + Application.unityVersion);
            if (EditorApplication.isPlayingOrWillChangePlaymode || EditorApplication.isCompiling)
                throw new BuildFailedException("Wait until the editor is idle and outside Play Mode.");
        }

        static void BuildFrom(string sourceRoot)
        {
            PrepareFrom(sourceRoot);
            string output = Path.Combine(ProjectRoot, "CityBuild");
            Directory.CreateDirectory(output);
            var build = new AssetBundleBuild { assetBundleName = BundleName, assetNames = new[] { PrefabPath } };
            var manifest = BuildPipeline.BuildAssetBundles(output, new[] { build },
                BuildAssetBundleOptions.ChunkBasedCompression | BuildAssetBundleOptions.StrictMode,
                BuildTarget.StandaloneWindows64);
            if (manifest == null) throw new BuildFailedException("Coastal City AssetBundle build failed.");
            if (manifest.GetAllDependencies(BundleName).Length != 0)
                throw new BuildFailedException("Runtime loader does not load dependency bundles.");
            Debug.Log("COASTAL_BUNDLE=" + Path.Combine(output, BundleName));
            Debug.Log("COASTAL_PREFAB_KEY=" + PrefabPath.ToLowerInvariant());
            var roundTrip = AssetBundle.LoadFromFile(Path.Combine(output, BundleName));
            if (roundTrip == null) throw new BuildFailedException("Built AssetBundle could not be reopened.");
            GameObject loadedInstance = null;
            try
            {
                var loadedPrefab = roundTrip.LoadAsset<GameObject>(PrefabPath.ToLowerInvariant());
                if (loadedPrefab == null) throw new BuildFailedException("Built bundle prefab key is missing.");
                loadedInstance = UnityEngine.Object.Instantiate(loadedPrefab);
                ValidateQuality(loadedInstance, ReadAnchors(Path.Combine(sourceRoot, "artifacts", "coastal-city", "layout.json")));
                foreach (var renderer in loadedInstance.GetComponentsInChildren<MeshRenderer>(true))
                    if (renderer.sharedMaterials.Any(m => m == null || m.shader == null))
                        throw new BuildFailedException("Built bundle contains unresolved materials/shaders.");
                Debug.Log("COASTAL_BUNDLE_ROUNDTRIP_OK prefab/materials/colliders/anchors");
            }
            finally
            {
                if (loadedInstance != null) UnityEngine.Object.DestroyImmediate(loadedInstance);
                roundTrip.Unload(true);
            }
            Debug.Log("COASTAL_BUILD_OK target=StandaloneWindows64 compression=LZ4 dependencies=0");
            // Never edit/copy the game's manifest or old map assets here.
        }

        static void PrepareFrom(string sourceRoot)
        {
            CheckEditor();
            string source = Path.Combine(sourceRoot, "artifacts", "coastal-city", "CoastalCity.fbx");
            string layoutFile = Path.Combine(sourceRoot, "artifacts", "coastal-city", "layout.json");
            if (!File.Exists(source)) throw new FileNotFoundException("Missing CoastalCity FBX", source);
            Anchor[] anchors = ReadAnchors(layoutFile); // Validate before importing anything.
            Directory.CreateDirectory(Path.GetDirectoryName(AbsoluteAsset(ModelPath)));
            if (!String.Equals(Path.GetFullPath(source), AbsoluteAsset(ModelPath), StringComparison.OrdinalIgnoreCase))
                File.Copy(source, AbsoluteAsset(ModelPath), true);
            AssetDatabase.ImportAsset(ModelPath, ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
            var importer = AssetImporter.GetAtPath(ModelPath) as ModelImporter;
            if (importer == null) throw new BuildFailedException("ModelImporter is missing.");
            importer.globalScale = 1;
            importer.useFileScale = true;
            importer.bakeAxisConversion = false; // Match old TestMap_C_City.fbx importer; probes verify the result.
            importer.preserveHierarchy = true;
            importer.importAnimation = false;
            importer.animationType = ModelImporterAnimationType.None;
            importer.importLights = false;
            importer.importCameras = false;
            importer.addCollider = false;
            importer.isReadable = true; // Static non-convex collision cooking and validation.
            importer.materialImportMode = ModelImporterMaterialImportMode.ImportStandard;
            importer.materialLocation = ModelImporterMaterialLocation.InPrefab;
            importer.SaveAndReimport();
            var model = AssetDatabase.LoadAssetAtPath<GameObject>(ModelPath);
            if (model == null) throw new BuildFailedException("Imported FBX has no model asset.");
            var root = new GameObject("CoastalCity");
            try
            {
                var geometry = new GameObject("Geometry");
                geometry.transform.SetParent(root.transform, false);
                // Preserve importer-produced root rotation/scale. Never reset the FBX root transform.
                var instance = UnityEngine.Object.Instantiate(model, geometry.transform, false);
                instance.name = "CoastalCityModel";
                CheckAxes(instance);
                foreach (var t in instance.GetComponentsInChildren<Transform>(true))
                    if (t.name.StartsWith("AxisProbe_", StringComparison.Ordinal))
                        UnityEngine.Object.DestroyImmediate(t.gameObject);
                if (instance.GetComponentsInChildren<Light>(true).Length != 0 ||
                    instance.GetComponentsInChildren<Camera>(true).Length != 0 ||
                    instance.GetComponentsInChildren<SkinnedMeshRenderer>(true).Length != 0)
                    throw new BuildFailedException("Map must contain static geometry only, without lights/cameras/skins.");
                foreach (var c in instance.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c);
                ConfigureGeometry(instance);
                var anchorRoot = new GameObject("Anchors");
                anchorRoot.transform.SetParent(root.transform, false);
                foreach (var anchor in anchors)
                {
                    var go = new GameObject(anchor.name);
                    go.transform.SetParent(anchorRoot.transform, false);
                    go.transform.position = anchor.position; // JSON already contains Unity WORLD anchors.
                    Debug.Log("COASTAL_ANCHOR name=" + anchor.name + " world=" + anchor.position.ToString("F3") + " path=Anchors/" + anchor.name);
                }
                ValidateQuality(root, anchors);
                GameObject saved = PrefabUtility.SaveAsPrefabAsset(root, PrefabPath);
                if (saved == null) throw new BuildFailedException("Failed to save CoastalCity prefab.");
                AssetDatabase.SaveAssets();
                Debug.Log("COASTAL_PREFAB_OK=" + PrefabPath);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }

        static void CheckAxes(GameObject model)
        {
            string[] names = { "AxisProbe_x", "AxisProbe_y", "AxisProbe_z" };
            Vector3[] expected = { Vector3.right, Vector3.forward, Vector3.up };
            var transforms = model.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < names.Length; ++i)
            {
                var matches = transforms.Where(t => t.name == names[i]).ToArray();
                if (matches.Length != 1) throw new BuildFailedException("FBX requires exactly one " + names[i]);
                Vector3 actual = matches[0].position;
                Debug.Log("COASTAL_AXIS " + names[i] + " actual=" + actual.ToString("F4") + " expected=" + expected[i]);
                if (Vector3.Distance(actual, expected[i]) > 0.005f)
                    throw new BuildFailedException("FBX axis/unit mismatch. Re-export from Blender and retry; expected x->x, y->+z, z->y, 1 metre. No Unity mirror applied.");
            }
        }

        static void ConfigureGeometry(GameObject instance)
        {
            Shader shader;
            if (GraphicsSettings.currentRenderPipeline == null) shader = Shader.Find("Standard");
            else if (GraphicsSettings.currentRenderPipeline.GetType().Name.IndexOf("Universal", StringComparison.OrdinalIgnoreCase) >= 0)
                shader = Shader.Find("Universal Render Pipeline/Lit");
            else throw new BuildFailedException("Unsupported active pipeline; provide a compatible Lit material policy.");
            if (shader == null) throw new BuildFailedException("Required Lit shader is unavailable.");
            Directory.CreateDirectory(AbsoluteAsset(MaterialFolder));
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            var materialMap = new Dictionary<Material, Material>();
            int materialIndex = 0;
            foreach (var renderer in instance.GetComponentsInChildren<MeshRenderer>(true))
            {
                var filter = renderer.GetComponent<MeshFilter>();
                if (filter == null || filter.sharedMesh == null) throw new BuildFailedException("Renderer without mesh: " + renderer.name);
                bool collision = renderer.name.StartsWith("COL_", StringComparison.Ordinal);
                bool decoration = renderer.name.StartsWith("DEC_", StringComparison.Ordinal);
                if (!collision && !decoration) throw new BuildFailedException("Unclassified mesh (requires COL_ or DEC_): " + renderer.name);
                renderer.gameObject.isStatic = true;
                renderer.enabled = true;
                renderer.forceRenderingOff = false;
                renderer.shadowCastingMode = ShadowCastingMode.On;
                renderer.receiveShadows = true;
                renderer.allowOcclusionWhenDynamic = false;
                var materials = renderer.sharedMaterials;
                for (int i = 0; i < materials.Length; ++i)
                {
                    Material source = materials[i];
                    if (source == null) throw new BuildFailedException("Missing Blender material: " + renderer.name);
                    Material converted;
                    if (!materialMap.TryGetValue(source, out converted))
                    {
                        Color color;
                        if (source.HasProperty("_BaseColor")) color = source.GetColor("_BaseColor");
                        else if (source.HasProperty("_Color")) color = source.GetColor("_Color");
                        else throw new BuildFailedException("Cannot read source material colour: " + source.name);
                        if (!Finite(color.r) || !Finite(color.g) || !Finite(color.b) || !Finite(color.a))
                            throw new BuildFailedException("Invalid source material colour: " + source.name);
                        string safeName = Regex.Replace(source.name, @"[^\p{L}\p{N}_-]", "_");
                        string path = MaterialFolder + "/" + (materialIndex++).ToString("D3") + "_" + safeName + ".mat";
                        converted = AssetDatabase.LoadAssetAtPath<Material>(path);
                        if (converted == null) { converted = new Material(shader); AssetDatabase.CreateAsset(converted, path); }
                        else converted.shader = shader;
                        if (converted.HasProperty("_BaseColor")) converted.SetColor("_BaseColor", color);
                        if (converted.HasProperty("_Color")) converted.SetColor("_Color", color);
                        if (converted.HasProperty("_BaseMap")) converted.SetTexture("_BaseMap", null);
                        if (converted.HasProperty("_MainTex")) converted.SetTexture("_MainTex", null);
                        if (converted.HasProperty("_Metallic")) converted.SetFloat("_Metallic", 0);
                        if (converted.HasProperty("_Smoothness")) converted.SetFloat("_Smoothness", 0.2f);
                        if (converted.HasProperty("_Glossiness")) converted.SetFloat("_Glossiness", 0.2f);
                        if (converted.HasProperty("_ReceiveShadows")) converted.SetFloat("_ReceiveShadows", 1);
                        converted.DisableKeyword("_RECEIVE_SHADOWS_OFF");
                        converted.SetShaderPassEnabled("ShadowCaster", true);
                        EditorUtility.SetDirty(converted);
                        materialMap.Add(source, converted);
                        Debug.Log("COASTAL_MATERIAL source=" + source.name + " rgba=" + color + " shader=" + shader.name);
                    }
                    materials[i] = converted;
                }
                renderer.sharedMaterials = materials;
                if (collision)
                {
                    var collider = renderer.gameObject.AddComponent<MeshCollider>();
                    collider.sharedMesh = filter.sharedMesh;
                    collider.convex = false;
                    collider.isTrigger = false;
                }
            }
        }

        static Anchor[] ReadAnchors(string path)
        {
            if (!File.Exists(path)) throw new FileNotFoundException("Missing layout JSON", path);
            string json = File.ReadAllText(path);
            // Accept both position:[x,y,z] and position:{x:...,y:...,z:...} JSON forms.
            json = Regex.Replace(json, "\"position\"\\s*:\\s*\\[([^\\]]*)\\]", match =>
            {
                string[] values = match.Groups[1].Value.Split(',');
                if (values.Length != 3) throw new BuildFailedException("Anchor position must contain exactly 3 numbers.");
                float[] xyz = values.Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray();
                if (xyz.Any(v => !Finite(v))) throw new BuildFailedException("Non-finite anchor position.");
                return "\"position\":{\"x\":" + values[0] + ",\"y\":" + values[1] + ",\"z\":" + values[2] + "}";
            });
            Layout layout = JsonUtility.FromJson<Layout>(json);
            if (layout == null || layout.anchors == null || layout.anchors.Length == 0)
                throw new BuildFailedException("layout.json requires a nonempty anchors list.");
            var positionObjects = Regex.Matches(json, "\"position\"\\s*:\\s*\\{([^{}]*)\\}");
            if (positionObjects.Count != layout.anchors.Length)
                throw new BuildFailedException("Every anchor requires an explicit position object or xyz array.");
            foreach (Match position in positionObjects)
                foreach (string axis in new[] { "x", "y", "z" })
                {
                    string pattern = "\"" + axis + "\"\\s*:\\s*(-?(?:0|[1-9][0-9]*)(?:\\.[0-9]+)?(?:[eE][+-]?[0-9]+)?)\\s*(?:,|$)";
                    Match number = Regex.Match(position.Groups[1].Value, pattern);
                    float parsed;
                    if (!number.Success || !float.TryParse(number.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) || !Finite(parsed))
                        throw new BuildFailedException("Anchor position requires explicit finite numeric x, y and z.");
                }
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var a in layout.anchors)
            {
                if (a == null || String.IsNullOrWhiteSpace(a.name) || a.name.Contains("/") || a.name.Contains("\\") || !names.Add(a.name))
                    throw new BuildFailedException("Anchor names must be nonempty, unique, and contain no path separators.");
                if (!Finite(a.position.x) || !Finite(a.position.y) || !Finite(a.position.z) ||
                    a.position.x < -70 || a.position.x > 70 || a.position.z < -55 || a.position.z > 65)
                    throw new BuildFailedException("Anchor outside playable land / invalid: " + a.name);
            }
            foreach (string name in RequiredAnchors)
                if (!names.Contains(name)) throw new BuildFailedException("Required anchor missing: " + name);
            return layout.anchors;
        }

        static bool Finite(float value) { return !float.IsNaN(value) && !float.IsInfinity(value); }

        static void ValidateQuality(GameObject root, Anchor[] anchors)
        {
            var renderers = root.GetComponentsInChildren<MeshRenderer>(true);
            long triangles = 0, vertices = 0, drawSlots = 0;
            int colliders = root.GetComponentsInChildren<MeshCollider>(true).Length;
            Bounds bounds = new Bounds();
            bool hasBounds = false;
            foreach (var renderer in renderers)
            {
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                vertices += mesh.vertexCount;
                drawSlots += mesh.subMeshCount;
                if (renderer.sharedMaterials.Length != mesh.subMeshCount)
                    throw new BuildFailedException("Material/submesh count mismatch: " + renderer.name);
                for (int i = 0; i < mesh.subMeshCount; ++i)
                {
                    if (mesh.GetTopology(i) != MeshTopology.Triangles) throw new BuildFailedException("Non-triangle mesh: " + renderer.name);
                    triangles += (long)mesh.GetIndexCount(i) / 3;
                }
                if (!hasBounds) { bounds = renderer.bounds; hasBounds = true; } else bounds.Encapsulate(renderer.bounds);
            }
            Debug.Log("COASTAL_QUALITY renderers=" + renderers.Length + " triangles=" + triangles + " vertices=" + vertices +
                " submeshDrawSlots=" + drawSlots + " colliders=" + colliders + " anchors=" + anchors.Length + " bounds=" + bounds);
            if (renderers.Length == 0 || renderers.Length >= 150 || triangles >= 200000 || colliders == 0)
                throw new BuildFailedException("Quality gate: require 1..149 renderers, <200000 triangles, at least one COL_ collider. Adjust Blender grouping/detail.");
            if (root.GetComponentsInChildren<Light>(true).Length != 0)
                throw new BuildFailedException("Prefab must not contain lights: runtime v1.0.6 provides the sun.");
            Physics.SyncTransforms();
            foreach (var anchor in anchors)
            {
                Vector3 origin = anchor.position + Vector3.up * 2;
                bool grounded = false;
                foreach (var collider in root.GetComponentsInChildren<MeshCollider>(true))
                {
                    RaycastHit hit;
                    if (collider.Raycast(new Ray(origin, Vector3.down), out hit, 2.75f) && hit.normal.y > 0.5f &&
                        Mathf.Abs(hit.point.y - anchor.position.y) <= 0.75f) { grounded = true; break; }
                }
                if (!grounded) throw new BuildFailedException("Anchor has no walkable COL_ surface within 0.75m: " + anchor.name);
                var ownColliders = new HashSet<Collider>(root.GetComponentsInChildren<Collider>(true));
                var blockers = Physics.OverlapCapsule(anchor.position + Vector3.up * 0.4f,
                    anchor.position + Vector3.up * 1.5f, 0.28f, ~0, QueryTriggerInteraction.Ignore)
                    .Where(c => ownColliders.Contains(c)).ToArray();
                if (blockers.Length != 0) throw new BuildFailedException("Anchor standing capsule blocked: " + anchor.name + " by " + blockers[0].name);
                Debug.Log("COASTAL_ANCHOR_VALID=" + anchor.name);
            }
        }
    }
}
#endif
