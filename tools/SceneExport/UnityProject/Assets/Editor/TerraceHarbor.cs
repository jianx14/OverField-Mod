using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static partial class TerraceHarbor
{
    const string Assets = "Assets/TerraceHarbor";
    static readonly string Output = Path.GetFullPath(Path.Combine(Application.dataPath, "../../../../artifacts/terrace-harbor"));
    static Transform district;
    static int meshIndex;
    static Material asphalt, amber, curb, pavers, garden, granite, water, trim, glass, copper, ivory, brick, clay, teal, timber, glassLight;
    static readonly Vector3[] RoadGuide = {
        P(11.5f, -29), P(11.5f, -12), P(11.5f, 7), P(17, 20, .3f), P(30, 31, 1.1f),
        P(40, 46, 2.1f), P(37, 60, 3.25f), P(23, 70, 3.7f), P(6, 75, 3.7f),
        P(-12, 75, 3.7f), P(-26, 67, 3.2f), P(-34, 55, 2.4f), P(-36, 38, 1.7f)
    };
    static Vector3 P(float x, float z, float y = 0) => new Vector3(x, y, z);
    static Color ColorHex(string code)
    {
        if (!ColorUtility.TryParseHtmlString("#" + code, out var color)) throw new ArgumentException(code);
        return color;
    }
    static Material Mat(string name, string color, float sheen = .05f)
    {
        string path = $"{Assets}/Materials/{name}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (!material)
        {
            material = new Material(Shader.Find("Standard"));
            AssetDatabase.CreateAsset(material, path);
        }
        material.color = ColorHex(color);
        material.SetFloat("_Glossiness", sheen);
        EditorUtility.SetDirty(material);
        return material;
    }
    static void Palette()
    {
        asphalt = Mat("Basalt asphalt", "393837"); amber = Mat("Double yellow", "BA934B");
        curb = Mat("Light limestone", "DED0BD"); pavers = Mat("Pedestrian sandstone", "BAAC98");
        garden = Mat("Coastal groundcover", "759255"); granite = Mat("Harbor granite", "817F73");
        water = Mat("Harbor water", "639FA7", .59f); trim = Mat("Bronze frames", "374043");
        glass = Mat("Deep harbor glazing", "4C7381", .48f); glassLight = Mat("Pale harbor glazing", "76979E", .48f);
        copper = Mat("Oxidized copper", "557D71", .25f); ivory = Mat("Warm ivory render", "E7D9C5");
        brick = Mat("Warm brick", "9F6256"); clay = Mat("Clay tile", "BC7259");
        teal = Mat("Blue enamel", "37586B"); timber = Mat("Honey oak", "AE825A");
    }
    static Transform Group(string name, Transform parent, Vector3 at, float angle = 0)
    {
        var group = new GameObject(name).transform;
        group.SetParent(parent, false);
        group.localPosition = at;
        group.localRotation = Quaternion.Euler(0, angle, 0);
        return group;
    }
    static GameObject Box(Transform parent, string name, Vector3 center, Vector3 scale, Material material)
    {
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = name;
        box.transform.SetParent(parent, false);
        box.transform.localPosition = center;
        box.transform.localScale = scale;
        box.GetComponent<Renderer>().sharedMaterial = material;
        UnityEngine.Object.DestroyImmediate(box.GetComponent<Collider>());
        return box;
    }
    static GameObject Shape(Transform parent, string name, Vector3[] vertices, int[] triangles, Material material, bool collision = false)
    {
        var mesh = new Mesh { name = name, vertices = vertices, triangles = triangles };
        mesh.RecalculateNormals();
        mesh.RecalculateBounds();
        string safeName = string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        string path = $"{Assets}/Meshes/{meshIndex++:D3}_{safeName}.asset";
        var cached = AssetDatabase.LoadAssetAtPath<Mesh>(path);
        if (cached)
        {
            EditorUtility.CopySerialized(mesh, cached);
            EditorUtility.SetDirty(cached);
            UnityEngine.Object.DestroyImmediate(mesh);
            mesh = cached;
        }
        else AssetDatabase.CreateAsset(mesh, path);
        var item = Group(name, parent, Vector3.zero).gameObject;
        item.AddComponent<MeshFilter>().sharedMesh = mesh;
        item.AddComponent<MeshRenderer>().sharedMaterial = material;
        if (collision) item.AddComponent<MeshCollider>().sharedMesh = mesh;
        return item;
    }
    static Vector3[] Curve(Vector3[] points)
    {
        var samples = new List<Vector3>();
        for (int i = 0; i < points.Length - 1; i++)
        {
            Vector3 a = points[Math.Max(i - 1, 0)], b = points[i], c = points[i + 1], d = points[Math.Min(i + 2, points.Length - 1)];
            for (int j = 0; j < 10; j++)
            {
                float t = j / 10f;
                samples.Add(.5f * ((2 * b) + (-a + c) * t + (2 * a - 5 * b + 4 * c - d) * t * t + (-a + 3 * b - 3 * c + d) * t * t * t));
            }
        }
        samples.Add(points[points.Length - 1]);
        return samples.ToArray();
    }
    static Vector3 Right(Vector3[] path, int i)
    {
        var direction = path[Math.Min(i + 1, path.Length - 1)] - path[Math.Max(i - 1, 0)];
        return new Vector3(direction.z, 0, -direction.x).normalized;
    }
    static void Strip(Transform parent, string name, Vector3[] samples, float left, float right, float lift, Material mat, bool collision = false, bool widenEntry = false)
    {
        var vertices = new List<Vector3>();
        var triangles = new List<int>();
        for (int i = 0; i < samples.Length; i++)
        {
            var center = samples[i] + Vector3.up * lift;
            var normal = Right(samples, i);
            float scale = widenEntry ? Mathf.Lerp(1.66f, 1, Mathf.SmoothStep(0, 1, (samples[i].z + 29) / 17f)) : 1;
            vertices.Add(center + normal * (left * scale));
            vertices.Add(center + normal * (right * scale));
            if (i == 0) continue;
            int a = 2 * (i - 1);
            triangles.AddRange(new[] { a, a + 2, a + 1, a + 1, a + 2, a + 3 });
        }
        Shape(parent, name, vertices.ToArray(), triangles.ToArray(), mat, collision);
    }
    static void Street(Transform parent)
    {
        var path = Curve(RoadGuide);
        var bed = path.Select((point,i) => point - Vector3.up * .075f).ToArray();
        Strip(parent, "Graded road embankment", bed, -5.25f, 5.25f, 0, granite, false, true);
        Strip(parent, "Bending double-yellow road", path, -3.25f, 3.25f, .035f, asphalt, true, true);
        foreach (float offset in new[] { -.12f, .12f })
            Strip(parent, "Double yellow centerline", path.Skip(2).ToArray(), offset - .038f, offset + .038f, .049f, amber);
        foreach (float sign in new[] { -1f, 1f })
        {
            float a = sign * 3.25f, b = sign * 3.46f, c = sign * 5.25f;
            Strip(parent, "Limestone curb", path, Mathf.Min(a,b), Mathf.Max(a,b), .155f, curb, false, true);
            Strip(parent, "Pedestrian sidewalk", path, Mathf.Min(b,c), Mathf.Max(b,c), .14f, pavers, true, true);
            var edge = path.Select((point,i) => point + (Right(path,i) * (5.25f * sign * Mathf.Lerp(1.66f,1,Mathf.SmoothStep(0,1,(point.z+29)/17f))))).ToArray();
            var fascia = edge.SelectMany(point => new[] { point + Vector3.up * .14f, new Vector3(point.x,-.12f,point.z) }).ToArray();
            var wall = Enumerable.Range(0, edge.Length - 1).SelectMany(i => {
                int k = 2*i;
                return sign > 0 ? new[]{k,k+1,k+2,k+1,k+3,k+2} : new[]{k,k+2,k+1,k+1,k+2,k+3};
            }).ToArray();
            Shape(parent, "Stone road embankment facing", fascia, wall, granite);
        }
        // A raised pedestrian court caps the end of the local access road.
        Terrace(parent, "End-of-street turning court", new[]{P(-42,37),P(-43,32),P(-40,27),P(-34,26),P(-29,31),P(-30,36),P(-30.8f,39),P(-41.3f,38)}, 1.73f,-.1f,pavers);
        for (int i = 0; i < 10; i++)
            Box(parent, "Garden crossing", P(8.75f + i * .61f, -5, .049f), P(.31f, 2.35f, .019f), curb);
        Group("Road anchor · +Z entering district", parent, RoadGuide[0] + Vector3.up * .035f);
    }
    static float Area(Vector3 a, Vector3 b, Vector3 c) => (b.x - a.x) * (c.z - a.z) - (b.z - a.z) * (c.x - a.x);
    static int[] Triangulate(Vector3[] outline)
    {
        var indices = Enumerable.Range(0, outline.Length).ToList();
        float sum = Enumerable.Range(0, outline.Length).Sum(i => Area(Vector3.zero, outline[i], outline[(i + 1) % outline.Length]));
        if (sum > 0) indices.Reverse();
        var result = new List<int>();
        while (indices.Count > 3)
        {
            bool clipped = false;
            for (int i = 0; i < indices.Count; i++)
            {
                int a = indices[(i + indices.Count - 1) % indices.Count], b = indices[i], c = indices[(i + 1) % indices.Count];
                if (Area(outline[a], outline[b], outline[c]) > -.0001f) continue;
                if (indices.Any(n => n != a && n != b && n != c && Area(outline[a], outline[b], outline[n]) <= 0 && Area(outline[b], outline[c], outline[n]) <= 0 && Area(outline[c], outline[a], outline[n]) <= 0)) continue;
                result.AddRange(new[] { a, b, c });
                indices.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) throw new InvalidOperationException("Could not triangulate terrace outline");
        }
        result.AddRange(indices);
        return result.ToArray();
    }
    static void Terrace(Transform parent, string name, Vector3[] outline, float top, float bottom, Material surface)
    {
        Shape(parent, name, outline.Select(p => P(p.x, p.z, top)).ToArray(), Triangulate(outline), surface, true);
        var shell = new List<Vector3>();
        var faces = new List<int>();
        bool positiveArea = Enumerable.Range(0, outline.Length).Sum(i => Area(Vector3.zero, outline[i], outline[(i + 1) % outline.Length])) > 0;
        for (int i = 0; i < outline.Length; i++)
        {
            var a = outline[i]; var b = outline[(i + 1) % outline.Length];
            int v = shell.Count;
            shell.AddRange(new[] { P(a.x,a.z,bottom), P(b.x,b.z,bottom), P(a.x,a.z,top), P(b.x,b.z,top) });
            faces.AddRange(positiveArea ? new[] { v, v+2, v+1, v+1, v+2, v+3 } : new[] { v, v+1, v+2, v+1, v+3, v+2 });
        }
        Shape(parent, name + " retaining wall", shell.ToArray(), faces.ToArray(), granite);
    }
    static void Terraces(Transform parent)
    {
        Terrace(parent, "Irregular shoreline", new[] { P(-6,-28),P(2,-29),P(21,-29),P(33,-14),P(46,-1),P(54,16),P(63,42),P(58,62),P(43,80),P(11,90),P(-18,89),P(-42,76),P(-49,59),P(-49,15),P(-34,-3) }, -.1f, -3.25f, garden);
        Terrace(parent, "Entrance forecourt", new[] { P(-22,-12),P(5.7f,-12),P(6.23f,13),P(10.6f,21),P(-11,28),P(-27,19),P(-34,7) }, .025f, -.1f, pavers);
        Terrace(parent, "Clay court", new[] { P(-34,17),P(-15,20),P(6,25),P(17,31),P(26,42),P(25,52),P(7,60),P(-16,63),P(-26,54),P(-29,39) }, 1.04f, -.1f, pavers);
        Terrace(parent, "Upper garden", new[] { P(-22,49),P(-4,49),P(17,49),P(30,53),P(28,61),P(17,67),P(0,70),P(-17,69),P(-26,62) }, 2.68f, -.1f, garden);
        Terrace(parent, "Harbor outlook", new[] { P(40,23),P(52,21),P(59,41),P(55,56),P(49,63),P(44,57),P(46,45),P(43,34) }, 1.14f, -.1f, pavers);
        Terrace(parent, "North terrace", new[] { P(-41,51),P(-38,68),P(-27,80),P(0,87),P(30,85),P(44,78),P(39,73),P(17,79),P(-13,80),P(-30,71) }, 2.2f, -.1f, garden);
        Box(parent,"Water",P(-28,-38,-1.25f),P(1600,1600,.16f),water).GetComponent<Renderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        Stair(parent, "Garden stairs", P(-3,45.38f,1.04f), 4.8f, 3.8f, 1.64f, 0);
        Stair(parent, "Clay court stairs", P(-15,18.38f,.025f), 5.5f, 3.42f, 1.015f, -8);
        Stair(parent, "Waterfront stairs", P(48,18,-.1f), 4.6f, 4.8f, 1.24f, 0);
    }
    static void Stair(Transform parent, string name, Vector3 start, float width, float run, float rise, float angle)
    {
        var root = Group(name, parent, start, angle);
        int steps = Mathf.CeilToInt(rise / .18f);
        for (int i = 1; i <= steps; i++)
        {
            float height = rise * i / steps;
            Box(root, "Tread", P(0, run * (i - .5f) / steps, height / 2), P(width, run / steps, height), i % 3 == 0 ? curb : pavers).AddComponent<BoxCollider>();
        }
    }
    static void Shot(Camera camera, string name, Vector3 eye, Vector3 aim, bool top = false, string destination = null, float orthoSize = 136)
    {
        camera.orthographic = top;
        camera.orthographicSize = orthoSize;
        camera.transform.position = eye;
        camera.transform.LookAt(aim, top ? Vector3.forward : Vector3.up);
        var target = new RenderTexture(1920, 1200, 24) { antiAliasing = 4 };
        var previous = RenderTexture.active;
        camera.targetTexture = target;
        camera.Render();
        RenderTexture.active = target;
        var image = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
        image.Apply();
        File.WriteAllBytes(Path.Combine(destination ?? Output, name + ".png"), image.EncodeToPNG());
        camera.targetTexture = null;
        RenderTexture.active = previous;
        UnityEngine.Object.DestroyImmediate(image);
        UnityEngine.Object.DestroyImmediate(target);
    }
    public static void Plan() => Build(true);
    public static void Run() => Build(false);
    static void Build(bool planOnly)
    {
        try
        {
            Directory.CreateDirectory(Output);
            foreach (string folder in new[] { Assets, Assets + "/Materials", Assets + "/Meshes" })
                if (!AssetDatabase.IsValidFolder(folder)) AssetDatabase.CreateFolder(Path.GetDirectoryName(folder).Replace('\\', '/'), Path.GetFileName(folder));
            meshIndex = 0;
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
            district = Group("Terrace Harbor", null, Vector3.zero);
            district.rotation = Quaternion.Euler(0, -90, 0);
            district.position = new Vector3(JunctionEdge - 29, .1679f, JunctionZ - 11.5f);
            Palette();
            Terraces(Group("Coast and three public terraces", district, Vector3.zero));
            Street(Group("Existing road interface and curving street", district, Vector3.zero));
            AddOriginalContext(scene);
            if (!planOnly)
            {
                FinishDistrict();
                ComposeReferenceFront();
            }
            RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = ColorHex("BBC8CF");
            RenderSettings.ambientEquatorColor = ColorHex("8A9290");
            RenderSettings.ambientGroundColor = ColorHex("777C7B");
            RenderSettings.fog = true;
            RenderSettings.fogMode = FogMode.Linear;
            RenderSettings.fogStartDistance = 105;
            RenderSettings.fogEndDistance = 470;
            RenderSettings.fogColor = ColorHex("99CBDD");
            var sun = new GameObject("Afternoon sun").AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.intensity = .92f;
            sun.color = ColorHex("FFE9CA");
            sun.transform.rotation = Quaternion.Euler(45, 151, 0);
            sun.shadows = LightShadows.Soft;
            QualitySettings.shadowDistance = 190;
            var camera = new GameObject("Harbor camera").AddComponent<Camera>();
            camera.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = ColorHex("99CBDD");
            camera.fieldOfView = 52;
            camera.farClipPlane = 750;
            Vector3 World(Vector3 point) => district.TransformPoint(point);
            var referenceEye = P(-42,-62,43);
            var referenceTarget = P(-54,-131,13.5f);
            camera.transform.position = referenceEye;
            camera.transform.LookAt(referenceTarget);
            AssetDatabase.SaveAssets();
            if (!planOnly) EditorSceneManager.SaveScene(scene, Assets + "/TerraceHarbor.unity");
            Shot(camera, planOnly ? "layout-plan" : "site-plan", P(-68,-89,320), P(-68,-89), true);
            Shot(camera, planOnly ? "layout-study" : "overview", P(-191,3,144), P(-69,-119,4));
            if (!planOnly)
            {
                Shot(camera, "street-entry", referenceEye, referenceTarget);
                Shot(camera, "road-junction", P(-62,-135,20), P(-82,JunctionZ,2));
                Shot(camera, "terrace-court", World(P(13,17,11)), World(P(-5,45,5)));
                Shot(camera, "harbor-walk", World(P(56,19,12)), World(P(42,54,6)));
            }
            Debug.Log("TERRACE_HARBOR_DONE " + (planOnly ? "layout" : "scene"));
            EditorApplication.Exit(0);
        }
        catch (Exception error)
        {
            Debug.LogException(error);
            EditorApplication.Exit(2);
        }
    }
}
