param(
    [Parameter(Mandatory=$true)][string]$SourceDirectory,
    [string]$Configuration = 'Release'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
$handoff = Join-Path $root 'server'
$destination = Join-Path $handoff 'latest'
$source = (Resolve-Path -LiteralPath $SourceDirectory).Path
# Merge an explicit deployment allowlist. Never remove user launch scripts, configuration or logs.
$names = @('Chat.Server.dll', 'Chat.Server.deps.json', 'Chat.Server.runtimeconfig.json')
foreach ($name in $names) {
    if (-not (Test-Path -LiteralPath (Join-Path $source $name) -PathType Leaf)) {
        throw "Missing server runtime file: $name"
    }
}
if (Test-Path -LiteralPath (Join-Path $source 'Chat.Server.pdb')) { $names += 'Chat.Server.pdb' }
New-Item -ItemType Directory -Path $destination -Force | Out-Null
foreach ($name in $names) {
    Copy-Item -LiteralPath (Join-Path $source $name) -Destination (Join-Path $destination $name) -Force
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SCREEN-DEPLOY.md') -Destination (Join-Path $destination 'DEPLOY.md') -Force
$names += 'DEPLOY.md'
$version = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $source 'Chat.Server.dll')).ProductVersion
$files = @($names | Sort-Object | ForEach-Object {
    $file = Get-Item -LiteralPath (Join-Path $destination $_)
    [ordered]@{ file=$_; sha256=(Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash; bytes=$file.Length }
})
[ordered]@{
    build=$version; configuration=$Configuration; framework='net9.0';
    sourceDirectory=$source; syncedUtc=[DateTime]::UtcNow.ToString('o'); files=$files
} | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 (Join-Path $destination 'build-manifest.json')
Write-Host "Saved server $version ($Configuration) -> $destination"
# Probe every existing destination before copying, so a running DLL does not cause a mixed set.
$handles = @()
$blocked = $false
try {
    foreach ($name in @($names) + @('build-manifest.json')) {
        $path = Join-Path $handoff $name
        if (Test-Path -LiteralPath $path) {
            $handles += [System.IO.File]::Open($path, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Write, [System.IO.FileShare]::Read)
        }
    }
} catch [System.IO.IOException] {
    $blocked = $true
    Write-Warning "server/ files are in use. Complete new output is in server/latest/. Stop the server before copying it to server/. No running process was stopped."
} finally {
    foreach ($handle in $handles) { $handle.Dispose() }
}
if (-not $blocked) {
    foreach ($name in @($names) + @('build-manifest.json')) {
        Copy-Item -LiteralPath (Join-Path $destination $name) -Destination (Join-Path $handoff $name) -Force
    }
    Write-Host "Synced handoff -> $handoff"
}
