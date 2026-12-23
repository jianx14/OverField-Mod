using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using AssetStudio;

if (args.Length == 0)
    throw new ArgumentException("Usage: NativePrefab <staging directory> [--inspect] [bundle ID ...]");
Console.OutputEncoding = Encoding.UTF8;
var root = Path.GetFullPath(args[0]);
var inspect = args.Contains("--inspect");
var selected = args.Skip(1).Where(arg => arg != "--inspect").Select(int.Parse).ToHashSet();
var options = new JsonSerializerOptions
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    WriteIndented = true,
};
var map = JsonSerializer.Deserialize<PrefabMap>(File.ReadAllText(Path.Combine(root, "native-prefab-map.json")), options)!;
var reports = Path.Combine(root, inspect ? "inspection" : "results");
Directory.CreateDirectory(reports);

foreach (var group in map.Groups.Where(group => selected.Count == 0 || selected.Contains(group.BundleId)))
{
    var results = new List<ExportResult>();
    if (group.Missing.Length != 0)
    {
        results.AddRange(group.AssetPaths.Select(path => new ExportResult(path, "missing_bundle", Detail: string.Join(", ", group.Missing))));
    }
    else
    {
        Console.WriteLine($"LOAD {group.BundleId}: {group.AssetPaths.Length} prefabs / {group.LoadFiles.Length} files");
        var manager = new AssetsManager();
        try
        {
            var stdout = Console.Out;
            try
            {
                Console.SetOut(TextWriter.Null);
                manager.LoadFiles(group.LoadFiles);
            }
            finally
            {
                Console.SetOut(stdout);
            }

            var containers = manager.assetsFileList
                .Where(file => string.Equals(file.originalPath, group.Source, StringComparison.OrdinalIgnoreCase))
                .SelectMany(file => file.Objects.OfType<AssetBundle>())
                .SelectMany(bundle => bundle.m_Container)
                .ToLookup(pair => pair.Key, StringComparer.OrdinalIgnoreCase);
            foreach (var path in group.AssetPaths)
            {
                var entries = containers[path].ToArray();
                if (entries.Length != 1)
                {
                    results.Add(new(path, "container_matches_" + entries.Length));
                    continue;
                }
                var entry = entries[0];
                if (!entry.Value.asset.TryGet<GameObject>(out var gameObject))
                {
                    results.Add(new(path, "unresolved_game_object", entry.Key));
                    continue;
                }
                try
                {
                    var transform = gameObject.m_Transform;
                    var sourceRoot = transform == null ? null : new RootTransform(
                        new[] { transform.m_LocalPosition.X, transform.m_LocalPosition.Y, transform.m_LocalPosition.Z },
                        new[] { transform.m_LocalRotation.X, transform.m_LocalRotation.Y, transform.m_LocalRotation.Z, transform.m_LocalRotation.W },
                        new[] { transform.m_LocalScale.X, transform.m_LocalScale.Y, transform.m_LocalScale.Z });
                    var result = inspect ? new ExportResult(path, "inspected", entry.Key, gameObject.m_Name)
                        : ExportPrefab(root, path, entry.Key, gameObject);
                    results.Add(result with { SourceRoot = sourceRoot });
                }
                catch (Exception failure)
                {
                    results.Add(new(path, "failed", entry.Key, gameObject.m_Name, Detail: failure.ToString()));
                }
            }
        }
        catch (Exception failure)
        {
            var processed = results.Select(row => row.AssetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);
            results.AddRange(group.AssetPaths.Where(path => !processed.Contains(path))
                .Select(path => new ExportResult(path, "bundle_failed", Detail: failure.ToString())));
        }
        finally
        {
            manager.Clear();
        }
    }
    var report = Path.Combine(reports, $"{group.BundleId}.json");
    File.WriteAllText(report + ".tmp", JsonSerializer.Serialize(new { map.Package, map.Version, group.BundleId, group.Hash, results }, options));
    File.Move(report + ".tmp", report, overwrite: true);
    foreach (var summary in results.GroupBy(result => result.Status))
        Console.WriteLine($"RESULT {group.BundleId}: {summary.Key}={summary.Count()}");
    GC.Collect();
}

static ExportResult ExportPrefab(string root, string path, string container, GameObject gameObject)
{
    var model = new ModelConverter(gameObject, ImageFormat.Png, Array.Empty<AnimationClip>());
    if (model.MeshList.Count == 0)
        return new(path, "no_preview_geometry", container, gameObject.m_Name);

    bool skinned = model.MeshList.Any(mesh => (mesh.BoneList?.Count ?? 0) != 0);
    foreach (var mesh in model.MeshList.Where(mesh => (mesh.BoneList?.Count ?? 0) == 0))
    foreach (var vertex in mesh.VertexList)
    {
        vertex.Weights = null;
        vertex.BoneIndices = null;
    }
    var id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path))).Substring(0, 16).ToLowerInvariant();
    var directory = Path.Combine(root, "previews", id);
    Directory.CreateDirectory(directory);
    var file = Path.Combine(directory, "preview.fbx");
    ModelExporter.ExportFbx(file, model, false, 0.25f, true, skinned, false, true, false, 1f, false, 1f, 3, false);
    if (!File.Exists(file) || new FileInfo(file).Length < 1000)
        throw new IOException("FBX exporter did not produce a usable file.");
    return new(path, "preview_exported", container, gameObject.m_Name,
        Path.GetRelativePath(root, file).Replace('\\', '/'), model.MeshList.Count,
        model.MeshList.Sum(mesh => mesh.VertexList.Count), model.TextureList.Count, model.MaterialList.Count);
}

record PrefabMap(string Package, string Version, PrefabGroup[] Groups);
record PrefabGroup(int BundleId, string Hash, string? Source, string[] LoadFiles, string[] Missing, string[] AssetPaths);
record RootTransform(float[] Position, float[] RotationQuaternion, float[] Scale);
record ExportResult(string AssetPath, string Status, string? Container = null, string? ObjectName = null,
    string? Preview = null, int Meshes = 0, int Vertices = 0, int Textures = 0, int Materials = 0,
    string? Detail = null, RootTransform? SourceRoot = null);
