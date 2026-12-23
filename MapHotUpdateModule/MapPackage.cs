using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace MapHotUpdateModule;

internal sealed class MapManifest
{
    public const string GardenScene = "Home_Day_001_Modify";
    [JsonProperty("map_id")] public string MapId { get; set; } = "city_map";
    [JsonProperty("version")] public string Version { get; set; } = "0.0.0";
    [JsonProperty("package_file")] public string PackageFile { get; set; } = "";
    [JsonProperty("package_sha256")] public string PackageSha256 { get; set; } = "";
    [JsonProperty("map_prefab")] public string MapPrefab { get; set; } = "";
    [JsonProperty("layout_file")] public string LayoutFile { get; set; } = "";
    [JsonProperty("hide_nonhuman_npcs")] public bool? HideNonHumanNpcs { get; set; }
    [JsonIgnore] public bool UsesLayout => !string.IsNullOrWhiteSpace(LayoutFile);
    [JsonProperty("player_spawn")] public string PlayerSpawn { get; set; } = "Anchors/PlayerSpawn";
    [JsonProperty("spawn_on_load")] public bool SpawnOnLoad { get; set; }
    [JsonProperty("compatibility_surfaces")] public bool CompatibilitySurfaces { get; set; }
    [JsonProperty("target_scene")] public string TargetScene { get; set; } = GardenScene;
    [JsonProperty("human_npc_prefabs")] public List<string> HumanNpcPrefabs { get; set; } = new();
    [JsonProperty("npc_parent")] public string NpcParent { get; set; } = "-------------------------------------------NPC(Clone)";
    [JsonProperty("blocked_terrain_names")] public List<string> BlockedTerrainNames { get; set; } = new();
    [JsonProperty("anchor_by_npc_id")] public Dictionary<string, string> AnchorByNpcId { get; set; } = new(StringComparer.Ordinal);
    [JsonProperty("anchor_by_prefab")] public Dictionary<string, string> AnchorByPrefab { get; set; } = new(StringComparer.Ordinal);

    public static MapManifest Load(string path)
    {
        if (!System.IO.File.Exists(path)) throw new InvalidOperationException("地图清单不存在: " + path);
        var value = JsonConvert.DeserializeObject<MapManifest>(System.IO.File.ReadAllText(path));
        if (value == null) throw new InvalidOperationException("地图清单为空: " + path);
        value.BlockedTerrainNames ??= new List<string>();
        value.HumanNpcPrefabs ??= new List<string>();
        if (!string.Equals(value.TargetScene, GardenScene, StringComparison.Ordinal))
            throw new InvalidOperationException("target_scene 仅允许花园场景 " + GardenScene);
        if (value.SpawnOnLoad && string.IsNullOrWhiteSpace(value.PlayerSpawn))
            throw new InvalidOperationException("spawn_on_load 需要有效的 player_spawn 锚点");
        if (value.UsesLayout && (!string.IsNullOrWhiteSpace(value.PackageFile) || !string.IsNullOrWhiteSpace(value.MapPrefab)))
            throw new InvalidOperationException("layout_file 不能与 package_file 或 map_prefab 同时配置");
        value.AnchorByNpcId ??= new Dictionary<string, string>(StringComparer.Ordinal);
        value.AnchorByPrefab ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(value.NpcParent)) value.NpcParent = "-------------------------------------------NPC(Clone)";
        return value;
    }
}
