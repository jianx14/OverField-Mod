using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace MapHotUpdateModule;

internal sealed class MapManifest
{
    [JsonProperty("map_id")] public string MapId { get; set; } = "city_map";
    [JsonProperty("version")] public string Version { get; set; } = "0.0.0";
    [JsonProperty("package_file")] public string PackageFile { get; set; } = "";
    [JsonProperty("package_sha256")] public string PackageSha256 { get; set; } = "";
    [JsonProperty("map_prefab")] public string MapPrefab { get; set; } = "";
    [JsonProperty("player_spawn")] public string PlayerSpawn { get; set; } = "Anchors/PlayerSpawn";
    [JsonProperty("target_scene")] public string TargetScene { get; set; } = "Home_Day_001_Modify";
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
        if (string.IsNullOrWhiteSpace(value.TargetScene)) throw new InvalidOperationException("target_scene 不能为空");
        value.AnchorByNpcId ??= new Dictionary<string, string>(StringComparer.Ordinal);
        value.AnchorByPrefab ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(value.NpcParent)) value.NpcParent = "-------------------------------------------NPC(Clone)";
        return value;
    }
}
