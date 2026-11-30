$ErrorActionPreference = 'Stop'
$modRoot = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$artifact = Join-Path $modRoot 'artifacts\coastal-city'
$gameMap = 'D:\TapTap\PC Games\176228\UserData\MapHotUpdate'
$builtBundle = 'C:\Users\86156\Desktop\工具\地图项目\My project\CityBuild\coastal_city'
$installedManifest = Join-Path $gameMap 'manifest.json'
if (!(Test-Path -LiteralPath $builtBundle)) { throw 'Build Unity bundle first.' }
$manifest = Get-Content -LiteralPath $installedManifest -Raw -Encoding utf8 | ConvertFrom-Json
$backup = Join-Path $gameMap ('backups\before-coastal-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Path $backup -Force | Out-Null
Copy-Item -LiteralPath $installedManifest -Destination (Join-Path $backup 'manifest.json')
# Keep the old working package for rollback, including any prior coastal version.
$oldPackage = Join-Path $gameMap $manifest.package_file
if (Test-Path -LiteralPath $oldPackage) { Copy-Item -LiteralPath $oldPackage -Destination $backup }
$manifest.map_id = 'coastal_city'
$manifest.version = 'COAST.001'
$manifest.package_file = 'coastal_city'
$manifest.package_sha256 = (Get-FileHash -LiteralPath $builtBundle -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest.map_prefab = 'assets/coastalcity/coastalcity.prefab'
$manifest.player_spawn = 'Anchors/PlayerSpawn'
$ids = [ordered]@{ '10001'='Cafe_Aya'; '10002'='Cafe_Azusa'; '10003'='Grocery_Shelly'; '10004'='Clothing_Richard'; '10007'='Jewelry_Yuyue'; '10008'='Seaside_Changtaishi' }
$prefabs = [ordered]@{ 'NPC_绫_咖啡店妹妹'='Cafe_Aya'; 'NPC_梓_咖啡店姐姐'='Cafe_Azusa'; 'NPC_雪莉_杂货店'='Grocery_Shelly'; 'NPC_理查德_服装店'='Clothing_Richard'; 'NPC_夕月_饰品店'='Jewelry_Yuyue'; 'NPC_常苔石_海边小摊'='Seaside_Changtaishi' }
$manifest.anchor_by_npc_id = [ordered]@{}
foreach ($entry in $ids.GetEnumerator()) { $manifest.anchor_by_npc_id[$entry.Key] = 'Anchors/' + $entry.Value }
$manifest.anchor_by_prefab = [ordered]@{}
foreach ($entry in $prefabs.GetEnumerator()) { $manifest.anchor_by_prefab[$entry.Key] = 'Anchors/' + $entry.Value }
foreach ($prefab in $prefabs.Keys) { if ($prefab -notin $manifest.human_npc_prefabs) { $manifest.human_npc_prefabs += $prefab } }
# Bundle first; publish the manifest only after verifying the copied bytes.
Copy-Item -LiteralPath $builtBundle -Destination (Join-Path $artifact 'coastal_city') -Force
Copy-Item -LiteralPath $builtBundle -Destination (Join-Path $gameMap 'coastal_city') -Force
if ((Get-FileHash -LiteralPath (Join-Path $gameMap 'coastal_city') -Algorithm SHA256).Hash.ToLowerInvariant() -ne $manifest.package_sha256) { throw 'Installed bundle SHA256 mismatch.' }
$json = $manifest | ConvertTo-Json -Depth 20
Set-Content -LiteralPath (Join-Path $artifact 'manifest.json') -Value $json -Encoding utf8
Set-Content -LiteralPath $installedManifest -Value $json -Encoding utf8
[ordered]@{ map_id=$manifest.map_id; sha256=$manifest.package_sha256; size=(Get-Item -LiteralPath $builtBundle).Length; backup=$backup; installed_manifest=$installedManifest; npc_mappings=$ids.Count } | ConvertTo-Json
