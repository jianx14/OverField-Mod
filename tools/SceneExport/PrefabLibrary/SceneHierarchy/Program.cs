// Read only. Inspect the serialized scene hierarchy and prefab container identities.
#nullable enable
using System.Text.Json;
using AssetStudio;

if (args.Length != 3) throw new ArgumentException("Usage: SceneHierarchy <scene|prefabs|geometry> <input> <out.json>");
object result = args[0] switch
{
    "scene" => ReadScene(args[1]),
    "prefabs" => ReadPrefabs(args[1]),
    "geometry" => ReadGeometry(args[1]),
    _ => throw new ArgumentException("Expected scene, prefabs or geometry mode.")
};
File.WriteAllText(args[2], JsonSerializer.Serialize(result));

static AssetsManager Load(params string[] paths)
{
    var manager = new AssetsManager();
    var stdout = Console.Out;
    try
    {
        Console.SetOut(TextWriter.Null);
        manager.LoadFiles(paths.Select(path => Path.GetFullPath(path)).ToArray());
    }
    finally { Console.SetOut(stdout); }
    if (manager.assetsFileList.Count == 0) throw new InvalidDataException($"No serialized files found in {paths[0]}.");
    return manager;
}

static object ReadScene(string path)
{
    var manager = Load(path);
    return manager.assetsFileList.Select(file => new
    {
        name = file.fileName,
        nodes = file.Objects.OfType<GameObject>().Where(go => go.m_Transform != null).Select(go =>
        {
            var t = go.m_Transform;
            if (t.m_GameObject.m_PathID != go.m_PathID || t.m_GameObject.m_FileID != 0)
                throw new InvalidDataException($"{file.fileName} has incoherent GameObject/Transform ownership for {go.m_PathID}.");
            return new
            {
                id = go.m_PathID,
                name = go.m_Name,
                transform = t.m_PathID,
                parent = t.m_Father.m_PathID,
                parentFile = t.m_Father.m_FileID,
                children = t.m_Children.Select(child => new[] { (long)child.m_FileID, child.m_PathID }),
                position = new[] { t.m_LocalPosition.X, t.m_LocalPosition.Y, t.m_LocalPosition.Z },
                scale = new[] { t.m_LocalScale.X, t.m_LocalScale.Y, t.m_LocalScale.Z }
            };
        }).ToArray()
    }).ToArray();
}

static object ReadPrefabs(string path)
{
    var bundlePaths = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path))!;
    var output = new Dictionary<string, object>();
    foreach (var (key, bundlePath) in bundlePaths)
    {
        var manager = Load(bundlePath);
        var rootNames = manager.assetsFileList.SelectMany(file => file.Objects.OfType<GameObject>())
            .Where(go => go.m_Transform?.m_Father.m_PathID == 0)
            .ToLookup(go => (go.assetsFile.fileName, go.m_Name));
        output.Add(key, manager.assetsFileList.SelectMany(file => file.Objects.OfType<AssetBundle>())
            .SelectMany(bundle => bundle.m_Container)
            .Where(entry => entry.Key.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase))
            .Select(entry =>
            {
                entry.Value.asset.TryGet<GameObject>(out var gameObject);
                return new
                {
                    assetPath = entry.Key,
                    name = gameObject?.m_Name,
                    serializedFile = gameObject?.assetsFile.fileName,
                    id = gameObject?.m_PathID,
                    isRoot = gameObject?.m_Transform?.m_Father.m_PathID == 0,
                    sameNameRoots = gameObject == null ? 0 : rootNames[(gameObject.assetsFile.fileName, gameObject.m_Name)].Count()
                };
            }).ToArray());
        manager.Clear();
    }
    return output;
}

static object ReadGeometry(string path)
{
    var requests = JsonSerializer.Deserialize<GeometryRequest[]>(File.ReadAllText(path))!;
    var output = new Dictionary<string, object>();
    foreach (var request in requests)
    {
        var manager = Load(request.Files);
        var primary = Path.GetFullPath(request.Files[0]);
        var files = manager.assetsFileList.Where(file => file.originalPath != null &&
            string.Equals(Path.GetFullPath(file.originalPath), primary, StringComparison.OrdinalIgnoreCase)).ToArray();
        var root = request.AssetPath == null
            ? files.SelectMany(file => file.Objects.OfType<GameObject>()).SingleOrDefault(go => go.m_Name == request.ObjectName)
            : files.SelectMany(file => file.Objects.OfType<AssetBundle>()).SelectMany(bundle => bundle.m_Container)
                .Where(entry => string.Equals(entry.Key, request.AssetPath, StringComparison.OrdinalIgnoreCase))
                .Select(entry => entry.Value.asset.TryGet<GameObject>(out var obj) ? obj : null).SingleOrDefault();
        if (root?.m_Transform == null)
            throw new InvalidDataException($"Could not resolve {request.AssetPath ?? request.ObjectName} in {primary} ({files.Length} serialized files)");
        output.Add(request.Name, MeshSizes(root.m_Transform).ToArray());
        manager.Clear();
    }
    return output;
}

static IEnumerable<object> MeshSizes(Transform node)
{
    if (node.m_GameObject.TryGet<GameObject>(out var obj))
    {
        var pointer = obj.m_MeshFilter?.m_Mesh ?? obj.m_SkinnedMeshRenderer?.m_Mesh;
        if (pointer != null && pointer.TryGet<Mesh>(out var mesh) && mesh.m_VertexCount > 0 && mesh.m_Vertices != null)
        {
            int stride = mesh.m_Vertices.Length / mesh.m_VertexCount;
            if (stride is 3 or 4)
            {
                var size = new float[3];
                for (int axis = 0; axis < 3; ++axis)
                {
                    float min = float.MaxValue, max = float.MinValue;
                    for (int i = axis; i < mesh.m_Vertices.Length; i += stride)
                    {
                        min = Math.Min(min, mesh.m_Vertices[i]);
                        max = Math.Max(max, mesh.m_Vertices[i]);
                    }
                    size[axis] = max - min;
                }
                yield return new { mesh.m_Name, mesh.m_VertexCount, size };
            }
        }
    }
    foreach (var child in node.m_Children)
        if (child.TryGet<Transform>(out var transform))
            foreach (var item in MeshSizes(transform)) yield return item;
}

record GeometryRequest(string Name, string[] Files, string? AssetPath, string? ObjectName);
