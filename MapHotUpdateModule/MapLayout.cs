using System;
using System.Collections.Generic;
using System.IO;
using Newtonsoft.Json;

namespace MapHotUpdateModule;

internal sealed class MapLayout
{
    [JsonProperty("schemaVersion", Required = Required.Always)] public int SchemaVersion { get; set; }
    [JsonProperty("objects", Required = Required.Always)] public LayoutObject[] Objects { get; set; } = Array.Empty<LayoutObject>();
    [JsonProperty("anchors")] public LayoutAnchor[]? Anchors { get; set; }

    public static MapLayout Load(string path)
    {
        try
        {
            var layout = JsonConvert.DeserializeObject<MapLayout>(File.ReadAllText(path));
            if (layout == null || layout.SchemaVersion != 1) throw new InvalidDataException("schemaVersion 必须为 1");
            layout.Validate();
            return layout;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            throw new InvalidDataException($"地图布局 {path} 无效: {ex.Message}", ex);
        }
    }

    private void Validate()
    {
        if (Objects.Length is < 1 or > 10000) throw new InvalidDataException("objects 必须包含 1 到 10000 个地景实例");
        for (var i = 0; i < Objects.Length; i++)
        {
            var where = $"objects[{i}]";
            var row = Objects[i] ?? throw new InvalidDataException(where + " 不能为空");
            row.Source.Validate(where);
            row.Position.Validate(where + ".position");
            row.Rotation.Normalize(where);
            row.Scale.Validate(where + ".scale");
            if (row.Scale.X == 0f || row.Scale.Y == 0f || row.Scale.Z == 0f)
                throw new InvalidDataException(where + ".scale 不能包含零值");
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var placementNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in Objects) placementNames.Add(row.InstanceName);
        foreach (var anchor in Anchors ?? Array.Empty<LayoutAnchor>())
        {
            if (anchor == null || !ValidSegments(anchor.Name.Split('/')) || !names.Add(anchor.Name))
                throw new InvalidDataException("anchors.name 路径无效或重复: " + anchor?.Name);
            if (placementNames.Contains(anchor.Name.Split('/')[0]))
                throw new InvalidDataException("anchors.name 与地景实例名称冲突: " + anchor.Name);
            anchor.Position.Validate(anchor.Name + ".position");
            anchor.Rotation.Normalize(anchor.Name);
        }
    }

    internal static bool ValidSegments(string[]? path) => path != null && path.Length > 0 &&
        Array.TrueForAll(path, segment => !string.IsNullOrWhiteSpace(segment) && !segment.Contains('\0'));
}

internal sealed class LayoutObject
{
    [JsonProperty("name")] public string? Name { get; set; }
    [JsonProperty("source", Required = Required.Always)] public LayoutSource Source { get; set; } = null!;
    [JsonProperty("position", Required = Required.Always)] public LayoutVector Position { get; set; } = null!;
    [JsonProperty("rotation", Required = Required.Always)] public LayoutRotation Rotation { get; set; } = null!;
    [JsonProperty("scale", Required = Required.Always)] public LayoutVector Scale { get; set; } = null!;
    [JsonProperty("meshColliders")] public bool MeshColliders { get; set; }

    [JsonIgnore] public string InstanceName => !string.IsNullOrWhiteSpace(Name) ? Name! :
        Source.IsScene ? Source.Path![^1] : Path.GetFileNameWithoutExtension(Source.Key!);
}

internal sealed class LayoutAnchor
{
    [JsonProperty("name", Required = Required.Always)] public string Name { get; set; } = "";
    [JsonProperty("position", Required = Required.Always)] public LayoutVector Position { get; set; } = null!;
    [JsonProperty("rotation", Required = Required.Always)] public LayoutRotation Rotation { get; set; } = null!;
}

internal sealed class LayoutSource
{
    [JsonProperty("kind", Required = Required.Always)] public string Kind { get; set; } = "";
    [JsonProperty("path")] public string[]? Path { get; set; }
    [JsonProperty("key")] public string? Key { get; set; }
    [JsonProperty("package")] public string? Package { get; set; }

    [JsonIgnore] public bool IsScene => Kind == "scene";
    [JsonIgnore] public string? PackageName => string.IsNullOrEmpty(Package) ? null : Package;
    [JsonIgnore] public string Description => IsScene ? string.Join("/", Path!) : $"{PackageName ?? "<default>"}:{Key}";
    [JsonIgnore] public (string? Package, string Key) PrefabLocation => (PackageName, Key!);

    public void Validate(string where)
    {
        // Unity JsonUtility writes a missing string as "" and a missing array as [].
        if (IsScene && MapLayout.ValidSegments(Path) && string.IsNullOrEmpty(Key) && PackageName == null) return;
        if (Kind == "prefab" && !string.IsNullOrWhiteSpace(Key) && Path is null or { Length: 0 } &&
            (PackageName == null || !string.IsNullOrWhiteSpace(PackageName))) return;
        throw new InvalidDataException(where + ".source 需要 scene/path 或 prefab/key（可选 package）");
    }
}

internal sealed class LayoutVector
{
    [JsonProperty("x", Required = Required.Always)] public float X { get; set; }
    [JsonProperty("y", Required = Required.Always)] public float Y { get; set; }
    [JsonProperty("z", Required = Required.Always)] public float Z { get; set; }

    public void Validate(string where)
    {
        if (!float.IsFinite(X) || !float.IsFinite(Y) || !float.IsFinite(Z))
            throw new InvalidDataException(where + " 必须包含有限数值");
    }
}

internal sealed class LayoutRotation
{
    [JsonProperty("x", Required = Required.Always)] public float X { get; set; }
    [JsonProperty("y", Required = Required.Always)] public float Y { get; set; }
    [JsonProperty("z", Required = Required.Always)] public float Z { get; set; }
    [JsonProperty("w", Required = Required.Always)] public float W { get; set; }

    public void Normalize(string where)
    {
        var length = Math.Sqrt((double)X * X + (double)Y * Y + (double)Z * Z + (double)W * W);
        if (!double.IsFinite(length) || length < 1e-8)
            throw new InvalidDataException(where + ".rotation 必须为有效的 xyzw 四元数");
        X = (float)(X / length);
        Y = (float)(Y / length);
        Z = (float)(Z / length);
        W = (float)(W / length);
    }
}
