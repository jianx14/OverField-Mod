using System.Text.Json;
using MapHotUpdateModule;

var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "MapHotUpdateModule/manifest.example.json")));
var known = doc.RootElement.GetProperty("human_npc_prefabs").EnumerateArray().Select(x => x.GetString()!).ToArray();
var byId = doc.RootElement.GetProperty("anchor_by_npc_id").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
var byPrefab = doc.RootElement.GetProperty("anchor_by_prefab").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!);
var cases = new (string Instance, string Prefab)[] {
    ("NPC_绫_咖啡店妹妹_10001", "NPC_绫_咖啡店妹妹"),
    ("NPC_梓_咖啡店姐姐_带垫脚_10002", "NPC_梓_咖啡店姐姐"),
    ("NPC_雪莉_杂货店_10003", "NPC_雪莉_杂货店"),
    ("NPC_理查德_服装店_10004", "NPC_理查德_服装店"),
    ("NPC_芳汀_引导内勤_带垫脚_10005", "NPC_芳汀_引导内勤"),
    ("NPC_荧荧_引导助理_10006", "NPC_荧荧_引导助理"),
    ("NPC_夕月_饰品店_10007", "NPC_夕月_饰品店"),
    ("NPC_常苔石_海边小摊_10008", "NPC_常苔石_海边小摊"),
    ("NPC_波特_探索部部长_10009", "NPC_波特_探索部部长")
};
var checks = 0;
void Equal(string? expected, string? actual, string label) {
    if (expected != actual) throw new Exception($"{label}: expected {expected}, got {actual}");
    checks++;
}
foreach (var c in cases) {
    Equal(c.Prefab, NpcIdentity.Normalize(c.Instance, known), c.Instance);
    Equal(c.Prefab, NpcIdentity.Normalize(c.Instance + "(Clone)", known), c.Instance + "(Clone)");
}
foreach (var c in cases.Take(4)) {
    Equal(byPrefab[c.Prefab], NpcIdentity.FindAnchor(c.Instance, NpcIdentity.Normalize(c.Instance, known), byId, byPrefab), "anchor " + c.Instance);
    Equal(byPrefab[c.Prefab], NpcIdentity.FindAnchor(c.Instance, NpcIdentity.Normalize(c.Instance, known), new Dictionary<string, string>(), byPrefab), "prefab fallback");
}
Equal("NPC_直辉_Fashion_1002", NpcIdentity.Normalize("NPC_直辉_Fashion_1002", known), "numeric prefab variant");
Equal("NPC_直辉_Fashion_1002", NpcIdentity.Normalize("NPC_直辉_Fashion_1002_10050(Clone)", known), "numeric variant instance");
Equal("NPC_绫_咖啡店妹妹_道具_10001", NpcIdentity.Normalize("NPC_绫_咖啡店妹妹_道具_10001", known), "reject similar prop");
Equal("NPC_兔_10001", NpcIdentity.Normalize("NPC_兔_10001", known), "reject unknown nonhuman");
Equal(null, NpcIdentity.FindAnchor(cases[4].Instance, cases[4].Prefab, byId, byPrefab), "unmapped human");
Equal("exact", NpcIdentity.FindAnchor(cases[0].Instance, cases[0].Prefab, new Dictionary<string, string> { [cases[0].Instance] = "exact", ["10001"] = "id" }, byPrefab), "exact instance priority");
Console.WriteLine($"PASS {checks} NPC identity and anchor checks (9 screenshot names)");
