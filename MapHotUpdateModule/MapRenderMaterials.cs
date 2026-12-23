using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace MapHotUpdateModule;

internal sealed class MapRenderMaterials : IDisposable
{
    private const string LitShaderName = "Universal Render Pipeline/Lit";
    private const string SurfaceName = "Map Hot Update/Terrace Surface";
    private static Shader? _compatibilityShader;
    private readonly Dictionary<Material, Material> _replacements = new();
    private readonly HashSet<Material> _owned = new();

    public static string PipelineDescription
    {
        get
        {
            var pipeline = GraphicsSettings.currentRenderPipeline;
            return pipeline == null ? "Built-in" : pipeline.name + " (" + pipeline.GetIl2CppType().FullName + ")";
        }
    }

    private static Shader GetCompatibilityShader()
    {
        if (_compatibilityShader != null) return _compatibilityShader;
        using var resource = typeof(MapRenderMaterials).Assembly.GetManifestResourceStream("terrace_harbor_surface")
            ?? throw new InvalidOperationException("模块缺少樱花港兼容材质包");
        using var buffer = new MemoryStream();
        resource.CopyTo(buffer);
        var bundle = AssetBundle.LoadFromMemory(buffer.ToArray());
        if (bundle == null) throw new InvalidOperationException("无法加载樱花港兼容材质包");
        try
        {
            var shader = bundle.LoadAsset("assets/terraceharbor/runtime/terraceharborsurface.shader")?.TryCast<Shader>();
            if (shader == null || shader.name != SurfaceName || !shader.isSupported)
                throw new InvalidOperationException("当前图形设备不支持樱花港兼容材质，设备=" + SystemInfo.graphicsDeviceType);
            _compatibilityShader = shader;
            return shader;
        }
        finally { bundle.Unload(_compatibilityShader == null); }
    }

    public void Repair(GameObject root, bool compatibilitySurfaces)
    {
        // URP Lit supplies both the forward lighting and ShadowCaster passes.
        var srp = GraphicsSettings.currentRenderPipeline != null;
        var names = srp
            ? new[] { LitShaderName, "Universal Render Pipeline/Simple Lit", "Universal Render Pipeline/Unlit", "Unlit/Color", "Sprites/Default" }
            : new[] { "Standard", "Unlit/Color", "Sprites/Default" };
        Shader? shader = null;
        foreach (var name in names)
        {
            var candidate = Shader.Find(name);
            if (candidate != null && candidate.isSupported) { shader = candidate; break; }
        }
        if (shader == null) throw new InvalidOperationException("没有找到可用的城市 Shader；pipeline=" + PipelineDescription);
        if (shader.name.Contains("Unlit", StringComparison.Ordinal) || shader.name == "Sprites/Default")
            Entry.Report("未找到 URP Lit/Simple Lit，暂用无光照材质保持可见；此模式没有阴影，需要地图包包含 URP Lit Shader。");
        var compatibility = compatibilitySurfaces ? GetCompatibilityShader() : null;
        var slots = 0;
        var compatibilitySlots = 0;
        foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
        {
            var materials = renderer.sharedMaterials.ToArray();
            for (var i = 0; i < materials.Length; i++)
            {
                var source = materials[i];
                if (source != null && _owned.Contains(source)) continue;
                if (compatibility != null && source != null && source.shader?.name == LitShaderName)
                {
                    if (!_replacements.TryGetValue(source, out var surface))
                    {
                        // Clone the packed material so textures, UVs and cutout settings stay intact.
                        surface = new Material(source) { shader = compatibility, shaderKeywords = Array.Empty<string>() };
                        _owned.Add(surface);
                        _replacements.Add(source, surface);
                    }
                    materials[i] = surface;
                    compatibilitySlots++;
                    continue;
                }
                // Leave authored game-compatible shaders alone; fix imported built-in materials.
                if (source != null && source.shader != null && source.shader.isSupported
                    && source.shader.name != "Standard" && source.shader.name != "Standard (Specular setup)"
                    && source.shader.name != "Universal Render Pipeline/Unlit") continue;
                Material? replacement = null;
                if (source != null) _replacements.TryGetValue(source, out replacement);
                if (replacement == null)
                {
                    var color = source == null ? Color.gray
                        : source.HasProperty("_BaseColor") ? source.GetColor("_BaseColor")
                        : source.HasProperty("_Color") ? source.GetColor("_Color") : Color.gray;
                    color.a = 1;
                    replacement = new Material(shader) { name = "MapRuntime_Surface_" + (source?.name ?? "Missing"), renderQueue = 2000 };
                    if (replacement.HasProperty("_BaseColor")) replacement.SetColor("_BaseColor", color);
                    if (replacement.HasProperty("_Color")) replacement.SetColor("_Color", color);
                    if (replacement.HasProperty("_BaseMap")) replacement.SetTexture("_BaseMap", Texture2D.whiteTexture);
                    if (replacement.HasProperty("_MainTex")) replacement.SetTexture("_MainTex", Texture2D.whiteTexture);
                    // Only alter properties implemented by the selected shader.
                    SetFloat(replacement, "_Surface", 0);
                    SetFloat(replacement, "_AlphaClip", 0);
                    SetFloat(replacement, "_Cull", (float)CullMode.Off);
                    SetFloat(replacement, "_ZWrite", 1);
                    SetFloat(replacement, "_SrcBlend", (float)BlendMode.One);
                    SetFloat(replacement, "_DstBlend", (float)BlendMode.Zero);
                    SetFloat(replacement, "_ReceiveShadows", 1);
                    SetFloat(replacement, "_Metallic", 0);
                    SetFloat(replacement, "_Smoothness", 0.25f);
                    replacement.DisableKeyword("_RECEIVE_SHADOWS_OFF");
                    replacement.SetShaderPassEnabled("ShadowCaster", true);
                    replacement.SetOverrideTag("RenderType", "Opaque");
                    _owned.Add(replacement);
                    if (source != null) _replacements[source] = replacement;
                    Entry.Report($"城市材质替换：{source?.name ?? "MISSING"} / {source?.shader?.name ?? "MISSING"} → {shader.name}；passes={replacement.passCount}");
                }
                materials[i] = replacement;
                slots++;
            }
            renderer.sharedMaterials = materials;
            // Original baked occluders can remain in the scene's occlusion data after hiding.
            renderer.allowOcclusionWhenDynamic = false;
            renderer.shadowCastingMode = ShadowCastingMode.On;
            renderer.receiveShadows = true;
        }
        Entry.Report($"城市材质检查：pipeline={PipelineDescription}；替换材质槽={slots}，兼容材质槽={compatibilitySlots}，运行时材质={_owned.Count}；城市动态遮挡已关闭");
    }

    private static void SetFloat(Material material, string name, float value)
    {
        if (material.HasProperty(name)) material.SetFloat(name, value);
    }

    public void Dispose()
    {
        foreach (var material in _owned) if (material != null) UnityEngine.Object.Destroy(material);
        _owned.Clear();
        _replacements.Clear();
    }
}
