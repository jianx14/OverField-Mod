using MapHotUpdateModule;
using Newtonsoft.Json.Linq;

if (args.Length != 1) throw new ArgumentException("Pass the Unity LayoutTest output directory.");

foreach (var mode in new[] { "Overlay", "Replace" })
{
    var directory = Path.Combine(args[0], mode);
    var manifest = MapManifest.Load(Path.Combine(directory, "manifest.json"));
    if (!manifest.UsesLayout || manifest.SpawnOnLoad || manifest.TargetScene != MapManifest.GardenScene)
        throw new InvalidDataException("Unexpected Unity manifest settings");
    if (mode == "Overlay" ? manifest.BlockedTerrainNames.Count != 0 :
        manifest.BlockedTerrainNames.Count != 4 || manifest.BlockedTerrainNames.Any(path => !path.StartsWith('/')))
        throw new InvalidDataException("Overlay or replacement hides incorrect scene roots");

    var layout = MapLayout.Load(Path.Combine(directory, manifest.LayoutFile));
    if (layout.Objects.Length != 2 || layout.Anchors?.Length != 0) throw new InvalidDataException("Missing original-scene or prefab placement");

    var scene = layout.Objects.Single(row => row.Source.IsScene);
    var prefab = layout.Objects.Single(row => !row.Source.IsScene);
    if (!scene.Source.Path!.SequenceEqual(new[] { "活动家具", "BuildingBlockCube_Black_27479473490231828" }) ||
        prefab.Source.PrefabLocation != ("DefaultPackage", "Assets/ResBundle/Life/采集物/挖矿/新挖矿-普通.prefab"))
        throw new InvalidDataException("Runtime parsed the wrong original resource identity");
    CheckVector(scene.Position, -17, 13, 53);
    CheckVector(prefab.Position, -15, 13, 53);
    CheckVector(prefab.Scale, 1.5f, 0.7f, 2f);
    CheckYaw(prefab.Rotation, 123);
    if (Math.Abs(scene.Scale.X * scene.Scale.Y * scene.Scale.Z + 0.000002f) > 1e-10f)
        throw new InvalidDataException("Legacy geometry scale or reflection was lost");
    Console.WriteLine($"MAP_LAYOUT_PARSE_OK {mode} ({layout.Objects.Length} objects)");
}

var fixture = Path.Combine(args[0], "Overlay");
var original = File.ReadAllText(Path.Combine(fixture, "layout.json"));
var scratch = Path.GetFullPath(Path.Combine(args[0], ".verification-" + Guid.NewGuid().ToString("N")));
Directory.CreateDirectory(scratch);
try
{
    var path = Path.Combine(scratch, "layout.json");
    var withAnchor = Write(path, layout => layout["anchors"] = JArray.Parse("""
        [{"name":"Anchors/PlayerSpawn", "position":{"x":2,"y":3,"z":4}, "rotation":{"x":0,"y":2,"z":0,"w":2}}]
        """));
    var spawn = MapLayout.Load(withAnchor).Anchors!.Single();
    if (spawn.Name != "Anchors/PlayerSpawn") throw new InvalidDataException("Spawn anchor path changed");
    CheckVector(spawn.Position, 2, 3, 4);
    CheckYaw(spawn.Rotation, 90);

    Reject(() => MapLayout.Load(Write(path, layout => layout["schemaVersion"] = 2)), "schemaVersion");
    Reject(() => MapLayout.Load(Write(path, layout => layout["objects"]![0]!["scale"]!["y"] = 0)), ".scale");
    Reject(() => MapLayout.Load(Write(path, layout => layout["objects"]![0]!["source"]!["path"] = new JArray("活动家具", ""))), ".source");
    var manifestPath = Path.Combine(scratch, "manifest.json");
    File.WriteAllText(manifestPath, """{"layout_file":"layout.json","package_file":"bundle"}""");
    Reject(() => MapManifest.Load(manifestPath), "layout_file");
    Console.WriteLine("MAP_LAYOUT_VALIDATION_OK (anchor, rotation, malformed layouts, mixed manifest modes)");
}
finally
{
    Directory.Delete(scratch, recursive: true);
}

string Write(string path, Action<JObject> mutate)
{
    var layout = JObject.Parse(original);
    mutate(layout);
    File.WriteAllText(path, layout.ToString());
    return path;
}

static void Reject(Action parse, string expected)
{
    try { parse(); }
    catch (Exception error) when ((error is InvalidDataException or InvalidOperationException) &&
                                  error.Message.Contains(expected, StringComparison.Ordinal)) { return; }
    throw new InvalidDataException("Expected parser refusal mentioning " + expected);
}

static void CheckYaw(LayoutRotation rotation, double degrees)
{
    var halfYaw = degrees * Math.PI / 360;
    var dot = rotation.Y * Math.Sin(halfYaw) + rotation.W * Math.Cos(halfYaw);
    if (Math.Abs(Math.Abs(dot) - 1) > 1e-5 || Math.Abs(rotation.X) > 1e-5 || Math.Abs(rotation.Z) > 1e-5)
        throw new InvalidDataException("Incorrect layout yaw");
}

static void CheckVector(LayoutVector vector, float x, float y, float z)
{
    if (Math.Abs(vector.X - x) > 1e-5f || Math.Abs(vector.Y - y) > 1e-5f || Math.Abs(vector.Z - z) > 1e-5f)
        throw new InvalidDataException("Incorrect position or scale");
}
