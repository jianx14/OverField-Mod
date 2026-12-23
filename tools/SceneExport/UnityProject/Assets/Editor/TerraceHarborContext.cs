using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static partial class TerraceHarbor
{
    const float JunctionEdge = -73.1101f;
    const float JunctionZ = -173f;
    const float JunctionHalfWidth = 8.715f;

    static bool IsLod0(Transform t)
    {
        for (; t; t = t.parent)
            if (t.name == "LOD1" || t.name == "LOD2" || t.name == "LOD3") return false;
        return true;
    }

    static bool Ancestor(Transform t, string name)
    {
        for (; t; t = t.parent)
            if (t.name == name) return true;
        return false;
    }

    static MeshRenderer CopyRenderer(MeshRenderer source, Transform parent)
    {
        var copy = Group(source.name, parent, Vector3.zero);
        copy.SetPositionAndRotation(source.transform.position, source.transform.rotation);
        copy.localScale = source.transform.lossyScale;
        copy.gameObject.AddComponent<MeshFilter>().sharedMesh = source.GetComponent<MeshFilter>().sharedMesh;
        var renderer = copy.gameObject.AddComponent<MeshRenderer>();
        renderer.sharedMaterials = source.sharedMaterials.Select(ContextMaterial).ToArray();
        return renderer;
    }

    static Material ContextMaterial(Material source)
    {
        if (!source || !source.HasProperty("_MainTex") || !source.mainTexture) return source;
        string name = source.name;
        string label = name + " " + source.mainTexture.name;
        bool Has(string key) => label.IndexOf(key, StringComparison.OrdinalIgnoreCase) >= 0;
        bool tree = Has("Tree") || Has("Leaf") || Has("Leaves");
        bool alphaCutout = tree || Has("Flower") || Has("Hedge") || Has("Shrub") || Has("Bush") || Has("Plant_Grass");
        if (!alphaCutout || Has("Trunk") || source.mainTexture is not Texture2D texture) return source;
        var globalId = GlobalObjectId.GetGlobalObjectIdSlow(source);
        string sourceId = globalId.assetGUID.ToString();
        string safeName = string.Concat(name.Select(c => char.IsLetterOrDigit(c) ? c : '_'));
        string path = $"{Assets}/Materials/VegetationCutout_{safeName}_{sourceId}.mat";
        var material = AssetDatabase.LoadAssetAtPath<Material>(path);
        if (material) return material;
        material = new Material(Shader.Find("Standard")) { mainTexture = MaskFoliageBackground(texture, sourceId, tree || Has("Flower") || Has("Bush")), color = source.color };
        material.SetFloat("_Mode", 1);
        material.SetInt("_SrcBlend", 1);
        material.SetInt("_DstBlend", 0);
        material.SetInt("_ZWrite", 1);
        material.SetFloat("_Glossiness", 0);
        material.SetFloat("_Cutoff", .38f);
        material.SetOverrideTag("RenderType", "TransparentCutout");
        material.EnableKeyword("_ALPHATEST_ON");
        material.renderQueue = 2450;
        AssetDatabase.CreateAsset(material, path);
        return material;
    }

    static Texture2D MaskFoliageBackground(Texture2D texture, string id, bool tree)
    {
        string path = $"{Assets}/Materials/FoliageMask_{id}.asset";
        var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
        if (existing) return existing;
        var temporary = RenderTexture.GetTemporary(texture.width, texture.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        Graphics.Blit(texture,temporary);
        RenderTexture.active = temporary;
        var copy = new Texture2D(texture.width,texture.height,TextureFormat.RGBA32,true) { name = texture.name + " alpha", wrapMode = texture.wrapMode };
        copy.ReadPixels(new Rect(0,0,texture.width,texture.height),0,0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(temporary);
        var pixels = copy.GetPixels32();
        int clipped = pixels.Count(pixel => pixel.a < 96);
        // Some extracted vegetation atlases carry an opaque white matte instead of alpha.
        if (tree || clipped < pixels.Length / 24)
            for (int i=0;i<pixels.Length;i++)
            {
                var pixel = pixels[i];
                int minimum = Math.Min(pixel.r,Math.Min(pixel.g,pixel.b));
                int maximum = Math.Max(pixel.r,Math.Max(pixel.g,pixel.b));
                if (minimum >= 209 && maximum-minimum <= 17) { pixel.a=0; pixels[i]=pixel; }
            }
        copy.SetPixels32(pixels);
        copy.Apply(true,false);
        EditorUtility.CompressTexture(copy, TextureFormat.DXT5, TextureCompressionQuality.Best);
        AssetDatabase.CreateAsset(copy,path);
        return copy;
    }

    static bool IsVisualDonor(MeshRenderer renderer)
    {
        if (renderer.name.EndsWith("_COL", StringComparison.OrdinalIgnoreCase)) return false;
        // The extracted scene duplicates its textured renderers with flat placeholder meshes.
        return renderer.sharedMaterials.Any(m => m && (m.mainTexture || (m.name != "No Name" && m.name != "Lit")));
    }

    static void AddOriginalContext(Scene target)
    {
        var source = EditorSceneManager.OpenScene("Assets/Scenes/ExportedScene.unity", OpenSceneMode.Additive);
        try
        {
            SceneManager.SetActiveScene(target);
            var context = Group("Original site · native coordinates", null, Vector3.zero);
            var shops = Group("Original BLOOM and adjoining shop row", context, Vector3.zero);
            var plaza = Group("Original garden plaza", context, Vector3.zero);
            var furnishings = Group("Original street vegetation and furniture", context, Vector3.zero);
            var road = Group("Original loop with localized junction opening", context, Vector3.zero);
            foreach (var root in source.GetRootGameObjects()) root.transform.localScale *= 100;
            var candidates = source.GetRootGameObjects().SelectMany(g => g.GetComponentsInChildren<MeshRenderer>())
                .Where(r => r.GetComponent<MeshFilter>() && r.GetComponent<MeshFilter>().sharedMesh && IsLod0(r.transform) && IsVisualDonor(r)).ToArray();
            foreach (var renderer in candidates)
            {
                var tr = renderer.transform;
                var center = renderer.bounds.center;
                if (renderer.name == "Home_BackGround_Road_01" && Ancestor(tr,"主城_背景_道路"))
                {
                    RecutRoad(renderer, road);
                    continue;
                }
                if (Ancestor(tr, "Home_Mid_Building_a") && center.z > -185 && center.z < -105)
                {
                    CopyRenderer(renderer, shops);
                    continue;
                }
                if (Ancestor(tr,"主城_背景_地板") && center.z < -95 && center.z > -180)
                {
                    var floor = CopyRenderer(renderer, shops).gameObject;
                    floor.AddComponent<MeshCollider>().sharedMesh = floor.GetComponent<MeshFilter>().sharedMesh;
                    continue;
                }
                bool nearBlock = center.x > -61 && center.x < 49 && center.z < -98 && center.z > -194;
                if (nearBlock && (Ancestor(tr,"主城_灌木_a") || Ancestor(tr,"主城_灌木_a_1") || Ancestor(tr,"主城_灌木_a_2") || Ancestor(tr,"主城_灌木_a_3")))
                {
                    CopyRenderer(renderer, shops);
                    continue;
                }
                if (center.x > -57 && center.x < 48 && center.z >= -85 && center.z < 34 && renderer.bounds.size.x < 100 && renderer.bounds.size.z < 110 &&
                    (tr.root.name.StartsWith("233_") || tr.root.name.StartsWith("134_")) && !Ancestor(tr,"公告牌树") && !Ancestor(tr,"主城_背景_道路"))
                {
                    var copy = CopyRenderer(renderer, plaza);
                    if (renderer.bounds.size.x > 15 && renderer.bounds.size.y < .55f && renderer.bounds.size.z > 10)
                        copy.gameObject.AddComponent<MeshCollider>().sharedMesh = copy.GetComponent<MeshFilter>().sharedMesh;
                    continue;
                }
                if ((tr.root.name.StartsWith("233_") || tr.root.name.StartsWith("134_")) && nearBlock && renderer.bounds.size.x < 20 && renderer.bounds.size.z < 20 &&
                    !(center.x < -44 && center.z > -128 && renderer.name.Contains("Tree")) &&
                    !Ancestor(tr,"公告牌树") && (renderer.name.Contains("Tree") || renderer.name.Contains("Chair") || renderer.name.Contains("Bench") || renderer.name.Contains("Lamp") || renderer.name.Contains("Flower") || renderer.name.Contains("Table") || renderer.name.Contains("Bush")))
                    CopyRenderer(renderer, furnishings);
            }
            if (road.childCount != 1 || shops.childCount < 6 || plaza.childCount == 0) throw new InvalidOperationException("Native city context was not recovered");
            Debug.Log($"NATIVE_CONTEXT shops={shops.childCount} plaza={plaza.childCount} furniture={furnishings.childCount}");
        }
        finally { EditorSceneManager.CloseScene(source, true); }
    }

    struct RoadVertex
    {
        public Vector3 Position;
        public Vector2 UV;
        public RoadVertex(Vector3 position, Vector2 uv) { Position = position; UV = uv; }
        public static RoadVertex Lerp(RoadVertex a, RoadVertex b, float t) => new RoadVertex(Vector3.LerpUnclamped(a.Position,b.Position,t), Vector2.LerpUnclamped(a.UV,b.UV,t));
    }

    static List<RoadVertex> ClipRoad(IReadOnlyList<RoadVertex> polygon, Func<Vector3,float> distance, bool keepInside)
    {
        var result = new List<RoadVertex>();
        if (polygon.Count == 0) return result;
        var previous = polygon[polygon.Count-1];
        float previousDistance = distance(previous.Position);
        foreach (var current in polygon)
        {
            float currentDistance = distance(current.Position);
            bool currentKept = keepInside ? currentDistance >= 0 : currentDistance <= 0;
            bool previousKept = keepInside ? previousDistance >= 0 : previousDistance <= 0;
            if (currentKept != previousKept)
                result.Add(RoadVertex.Lerp(previous,current,previousDistance/(previousDistance-currentDistance)));
            if (currentKept) result.Add(current);
            previous = current;
            previousDistance = currentDistance;
        }
        return result;
    }

    static void RecutRoad(MeshRenderer source, Transform parent)
    {
        var mesh = source.GetComponent<MeshFilter>().sharedMesh;
        if (mesh.subMeshCount != 1) throw new InvalidOperationException("Native road submesh count changed");
        var world = mesh.vertices.Select(source.transform.TransformPoint).ToArray();
        var uv = mesh.uv;
        var indices = mesh.GetTriangles(0);
        var vertices = new List<Vector3>();
        var uvs = new List<Vector2>();
        var triangles = new List<int>();
        Func<Vector3,float>[] opening = { p => JunctionEdge - p.x, p => p.z - (JunctionZ - JunctionHalfWidth), p => JunctionZ + JunctionHalfWidth - p.z };
        for (int i = 0; i < indices.Length; i += 3)
        {
            var remaining = new List<RoadVertex>();
            for (int j=0;j<3;j++) remaining.Add(new RoadVertex(world[indices[i+j]], uv[indices[i+j]]));
            foreach (var boundary in opening)
            {
                var outside = ClipRoad(remaining,boundary,false);
                for (int k=2;k<outside.Count;k++)
                {
                    var a = outside[0]; var b = outside[k-1]; var c = outside[k];
                    if (Vector3.Cross(b.Position-a.Position,c.Position-a.Position).sqrMagnitude < 1e-10f) continue;
                    foreach (var vertex in new[]{a,b,c})
                    {
                        triangles.Add(vertices.Count);
                        vertices.Add(vertex.Position);
                        uvs.Add(vertex.UV);
                    }
                }
                remaining = ClipRoad(remaining,boundary,true);
            }
        }
        var rebuilt = Shape(parent,"Native Road_01 · branch opening only",vertices.ToArray(),triangles.ToArray(),source.sharedMaterial,true);
        var rebuiltMesh = rebuilt.GetComponent<MeshFilter>().sharedMesh;
        rebuiltMesh.uv = uvs.ToArray();
        rebuiltMesh.RecalculateTangents();
        EditorUtility.SetDirty(rebuiltMesh);
    }
}
