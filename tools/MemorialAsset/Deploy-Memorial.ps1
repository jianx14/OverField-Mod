$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$artifact = Join-Path $root 'artifacts\memorial'
$bundle = Join-Path $artifact 'memorial.bundle'
$verification = Get-Content (Join-Path $artifact 'unity-verification.json') -Raw -Encoding utf8 | ConvertFrom-Json
if ($verification.verdict -ne 'pass') { throw 'Unity bundle verification did not pass' }
$target = Join-Path $root 'GameMods\Mods\Resources\memorial'
New-Item -ItemType Directory -Path $target -Force | Out-Null
if (Test-Path (Join-Path $target 'placement.json')) {
    $backup = Join-Path $artifact ('backup-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    New-Item -ItemType Directory -Path $backup | Out-Null
    Copy-Item (Join-Path $target '*') $backup
}
Copy-Item -LiteralPath $bundle -Destination (Join-Path $target 'memorial.bundle') -Force
$hash = (Get-FileHash $bundle -Algorithm SHA256).Hash.ToLowerInvariant()
$config = [ordered]@{
 version = 1
 enabled = $true
 scene = 'Home_Day_001_Modify'
 position = [ordered]@{ x=-19.1168; y=13.625516; z=52.7025 }
 yaw = 204.315483
 bundle = 'memorial/memorial.bundle'
 sha256 = $hash
 prefab = 'assets/memorial/memorial.prefab'
 face_material_names = @('MemorialFace')
 face_renderer_names = @('MemorialFace')
 add_collider = $false
}
$json = $config | ConvertTo-Json -Depth 8
# UTF8 without BOM is required by the strict config parser.
[System.IO.File]::WriteAllText((Join-Path $target 'placement.json'), $json, (New-Object System.Text.UTF8Encoding($false)))
[System.IO.File]::WriteAllText((Join-Path $artifact 'placement.json'), $json, (New-Object System.Text.UTF8Encoding($false)))
if ((Get-FileHash (Join-Path $target 'memorial.bundle')).Hash.ToLowerInvariant() -ne $hash) { throw 'Installed hash mismatch' }
Write-Output $json
Write-Output "DEPLOYED $target"
