param(
    [Parameter(Mandatory = $true)][string]$GameDirectory,
    [string]$ModSourceDirectory
)
$ErrorActionPreference = 'Stop'

function Assert-PlainPath([string]$Path) {
    if ($Path -split '[\\/]' -contains '..') { throw 'Parent traversal is not allowed; select the physical directory directly.' }
    $full = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Path)
    if ($full.Length -gt [IO.Path]::GetPathRoot($full).Length) { $full = $full.TrimEnd([char[]]'\/') }
    $part = $full
    while ($part) {
        if (Test-Path -LiteralPath $part) {
            $item = Get-Item -LiteralPath $part -Force
            if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Reparse points are not allowed: $part"
            }
        }
        $parent = [IO.Path]::GetDirectoryName($part)
        if ($parent -eq $part) { break }
        $part = $parent
    }
    return $full
}

function Assert-PlainTree([string]$Path) {
    [void](Assert-PlainPath $Path)
    if (!(Test-Path -LiteralPath $Path)) { return }
    # Recurse manually so a junction is rejected before its children are visited.
    foreach ($child in @(Get-ChildItem -LiteralPath $Path -Force)) {
        if ($child.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Reparse points are not allowed: $($child.FullName)"
        }
        if ($child.PSIsContainer) { Assert-PlainTree $child.FullName }
    }
}

function Assert-GameStopped([string]$Game) {
    $exe = Join-Path $Game 'launcher.exe'
    foreach ($process in @(Get-Process -Name 'launcher' -ErrorAction SilentlyContinue)) {
        if (!$process.Path -or $process.Path -eq $exe) {
            throw 'Exit OverField before installing (a launcher process is running).'
        }
    }
}

$game = Assert-PlainPath $GameDirectory
if (!(Test-Path -LiteralPath $game -PathType Container)) { throw 'GameDirectory must be an existing prepared home/Client directory.' }
Assert-GameStopped $game
if ((Split-Path -Leaf $game) -ine 'Client') { throw 'Select the prepared OF_SF home/Client directory.' }
$markerPath = Join-Path $game '.of-private-client.json'
$homeConfigPath = Join-Path (Split-Path -Parent $game) 'client-config.json'
foreach ($path in @($markerPath, $homeConfigPath)) {
    [void](Assert-PlainPath $path)
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Prepared OF_SF ownership marker/config is missing: $path" }
}
$marker = Get-Content -LiteralPath $markerPath -Raw | ConvertFrom-Json
$homeConfig = Get-Content -LiteralPath $homeConfigPath -Raw | ConvertFrom-Json
if ($marker.instance -isnot [string] -or [string]::IsNullOrWhiteSpace($marker.instance) -or
    $homeConfig.instance -isnot [string] -or $marker.instance -cne $homeConfig.instance) {
    throw 'OF_SF Client marker and parent client-config.json instance do not match.'
}
foreach ($file in @('launcher.exe', 'GameAssembly.dll')) {
    $path = Join-Path $game $file
    [void](Assert-PlainPath $path)
    if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Prepared client is incomplete: $file" }
}
$dataPath = Join-Path $game 'launcher_Data'
[void](Assert-PlainPath $dataPath)
if (!(Test-Path -LiteralPath $dataPath -PathType Container)) { throw 'Prepared client is missing launcher_Data.' }
# The main installer writes only Mods and UserData. Validate those trees before it runs.
foreach ($directory in @('MelonLoader', 'Mods', 'Plugins', 'UserLibs', 'UserData')) {
    $path = Join-Path $game $directory
    if ((Test-Path -LiteralPath $path) -and !(Test-Path -LiteralPath $path -PathType Container)) { throw "Expected a directory: $path" }
    Assert-PlainTree $path
}
[void](Assert-PlainPath (Join-Path $game 'winhttp.dll'))
if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'client/OverField.PrivateServer.dll') -PathType Leaf)) {
    throw 'Build ClientRedirect/ClientRedirect.csproj first.'
}

$configPath = Join-Path $game 'UserData/private-server.json'
if (Test-Path -LiteralPath $configPath) {
    $previous = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    if ($null -eq $previous -or $previous.GetType() -ne [System.Management.Automation.PSCustomObject]) { throw 'Existing private-server.json must be a JSON object; no files changed.' }
}
$hasLoader = Test-Path -LiteralPath (Join-Path $game 'MelonLoader') -PathType Container
$hasProxy = Test-Path -LiteralPath (Join-Path $game 'winhttp.dll') -PathType Leaf
if ($hasLoader -ne $hasProxy) { throw 'Incomplete target loader: MelonLoader and winhttp.dll must both exist, or both be absent.' }
$copies = @()
if ($ModSourceDirectory) {
    $source = Assert-PlainPath $ModSourceDirectory
    if (!(Test-Path -LiteralPath $source -PathType Container)) { throw 'ModSourceDirectory must be an existing game directory.' }
    $separator = [IO.Path]::DirectorySeparatorChar
    $gamePrefix = $game.TrimEnd($separator) + $separator
    $sourcePrefix = $source.TrimEnd($separator) + $separator
    if ($game -ieq $source -or $gamePrefix.StartsWith($sourcePrefix, [StringComparison]::OrdinalIgnoreCase) -or
        $sourcePrefix.StartsWith($gamePrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Mod source and target must be separate, non-nested directories.'
    }
    Assert-GameStopped $source
    if (!(Test-Path -LiteralPath (Join-Path $source 'MelonLoader') -PathType Container) -or
        !(Test-Path -LiteralPath (Join-Path $source 'winhttp.dll') -PathType Leaf)) {
        throw 'Mod source must contain MelonLoader and the real winhttp.dll loader.'
    }
    # Validate the complete allowlisted source before making any changes.
    foreach ($directory in @('MelonLoader', 'Mods', 'Plugins', 'UserLibs')) {
        if ($hasLoader -and $directory -eq 'MelonLoader') { continue }
        $root = Join-Path $source $directory
        Assert-PlainTree $root
        if (!(Test-Path -LiteralPath $root)) { continue }
        if (!(Test-Path -LiteralPath $root -PathType Container)) { throw "Expected a directory: $root" }
        foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Recurse -Force)) {
            # Redirect deployment/backups belong to Install-Client.ps1; never import resource bundles.
            if ($file.Name -like 'OverField.PrivateServer.dll*' -or $file.Extension -ieq '.bundle') { continue }
            $relative = $file.FullName.Substring($sourcePrefix.Length)
            $destination = Join-Path $game $relative
            [void](Assert-PlainPath $destination)
            if (!(Test-Path -LiteralPath $destination)) {
                $copies += [pscustomobject]@{ Source = $file.FullName; Destination = $destination }
            } elseif (!(Test-Path -LiteralPath $destination -PathType Leaf)) { throw "Expected a file: $destination" }
        }
    }
    $sourceLoader = Join-Path $source 'winhttp.dll'
    [void](Assert-PlainPath $sourceLoader)
    $destinationLoader = Join-Path $game 'winhttp.dll'
    if (!(Test-Path -LiteralPath $destinationLoader)) {
        $copies += [pscustomobject]@{ Source = $sourceLoader; Destination = $destinationLoader }
    } elseif (!(Test-Path -LiteralPath $destinationLoader -PathType Leaf)) { throw 'Target winhttp.dll is not a file.' }
} elseif (!(Test-Path -LiteralPath (Join-Path $game 'MelonLoader') -PathType Container)) {
    throw 'No MelonLoader found. Supply an existing mod game root with -ModSourceDirectory.'
}

Assert-GameStopped $game
# Missing files only: existing loader/plugins are never overwritten, so no loader backup is needed.
# The main installer backs up its redirect DLL and private-server.json before replacing them.
foreach ($copy in $copies) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $copy.Destination) -Force | Out-Null
    [IO.File]::Copy($copy.Source, $copy.Destination, $false)
}
# Preserve an empty MelonLoader directory in synthetic/minimal source trees too.
if ($ModSourceDirectory -and !(Test-Path -LiteralPath (Join-Path $game 'MelonLoader'))) {
    New-Item -ItemType Directory -Path (Join-Path $game 'MelonLoader') | Out-Null
}
& (Join-Path $PSScriptRoot 'Install-Client.ps1') -GameDirectory $game -LoginBackend OFSFLauncher
Write-Host "OFSFLauncher client installed; copied $($copies.Count) missing loader/mod files. Launch through OF_SF Launcher manually."
