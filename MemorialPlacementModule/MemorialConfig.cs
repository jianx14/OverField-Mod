using System;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace MemorialPlacementModule;

internal sealed class MemorialPosition
{
    [JsonProperty("x", Required = Required.Always)] public float X { get; set; }
    [JsonProperty("y", Required = Required.Always)] public float Y { get; set; }
    [JsonProperty("z", Required = Required.Always)] public float Z { get; set; }
}
internal sealed class MemorialConfig
{
    [JsonProperty("version")] public int Version { get; set; } = 1;
    [JsonProperty("enabled")] public bool Enabled { get; set; } = true;
    [JsonProperty("scene", Required = Required.Always)] public string Scene { get; set; } = "";
    [JsonProperty("position", Required = Required.Always)] public MemorialPosition Position { get; set; } = new();
    [JsonProperty("yaw", Required = Required.Always)] public float Yaw { get; set; }
    [JsonProperty("bundle")] public string Bundle { get; set; } = "memorial/memorial.bundle";
    [JsonProperty("sha256", Required = Required.Always)] public string Sha256 { get; set; } = "";
    [JsonProperty("prefab")] public string Prefab { get; set; } = "assets/memorial/memorial.prefab";
    [JsonProperty("face_material_names")] public string[] FaceMaterialNames { get; set; } = new[] { "MemorialFace" };
    [JsonProperty("face_renderer_names")] public string[] FaceRendererNames { get; set; } = new[] { "MemorialFace" };
    [JsonProperty("add_collider")] public bool AddCollider { get; set; }

    internal static MemorialConfig Parse(string text)
    {
        // Disallow duplicate properties so operators do not accidentally deploy ambiguous coordinates/hashes.
        var json = JObject.Parse(text, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        var config = json.ToObject<MemorialConfig>() ?? throw new InvalidDataException("配置为空");
        if (config.Version != 1 || string.IsNullOrWhiteSpace(config.Scene) || config.Scene.Length > 256 || config.Scene.Any(char.IsControl))
            throw new InvalidDataException("version 必须为1，scene必须是明确的场景名");
        if (config.Position == null || !Finite(config.Position.X) || !Finite(config.Position.Y) || !Finite(config.Position.Z) || !Finite(config.Yaw))
            throw new InvalidDataException("position/yaw 必须是有限数值");
        if (config.Sha256 == null || config.Sha256.Length != 64 || !config.Sha256.All(Uri.IsHexDigit))
            throw new InvalidDataException("sha256 必须是64位十六进制 SHA256");
        config.Sha256 = config.Sha256.ToLowerInvariant();
        if (!ValidBundlePath(config.Bundle)) throw new InvalidDataException("bundle必须是memorial/目录内的安全相对路径");
        if (string.IsNullOrWhiteSpace(config.Prefab) || !config.Prefab.StartsWith("assets/", StringComparison.Ordinal) || !config.Prefab.EndsWith(".prefab", StringComparison.Ordinal) || config.Prefab.Contains("..") || config.Prefab.Contains('\\'))
            throw new InvalidDataException("prefab必须是assets/开头的小写bundle资产路径");
        if (config.FaceMaterialNames == null || config.FaceRendererNames == null ||
            config.FaceMaterialNames.Concat(config.FaceRendererNames).Any(s => string.IsNullOrWhiteSpace(s) || s.Length > 256 || s.Any(char.IsControl)))
            throw new InvalidDataException("碑面材质/渲染器名称列表无效");
        return config;
    }
    private static bool Finite(float n) => !float.IsNaN(n) && !float.IsInfinity(n);
    internal static bool ValidBundlePath(string value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 256 &&
        value.StartsWith("memorial/", StringComparison.Ordinal) && value.EndsWith(".bundle", StringComparison.Ordinal) &&
        value.Split('/').All(part => part.Length > 0 && part != "." && part != ".." && part.All(c => (c >= 'a' && c <= 'z' || c >= 'A' && c <= 'Z' || c >= '0' && c <= '9') || c == '_' || c == '-' || c == '.'));
}
internal sealed class PreparedMemorial
{
    internal MemorialConfig Config { get; }
    internal string BundlePath { get; }
    internal PreparedMemorial(MemorialConfig config, string bundlePath) { Config = config; BundlePath = bundlePath; }
}
