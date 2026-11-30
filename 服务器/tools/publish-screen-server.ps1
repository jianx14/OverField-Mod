param([string]$OutputDirectory, [string]$ArtifactsDirectory)
$ErrorActionPreference = 'Stop'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\ScreenSizeProtocol\release' }
if (-not $ArtifactsDirectory) { $ArtifactsDirectory = Join-Path $root 'artifacts\ScreenSizeProtocol\build' }
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)
if ($OutputDirectory -match '(?i)[\\/]Debug([\\/]|$)') { throw 'SCREEN release output must not be a Debug directory.' }
$serverRoot = Split-Path $PSScriptRoot -Parent
$project = Join-Path $serverRoot 'Chat.Server\Chat.Server.csproj'
# Publish only this project into a fresh staging directory. Never copy bin/Debug or archive an existing output directory.
$staging = Join-Path ([System.IO.Path]::GetTempPath()) ('screen-server-publish-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $staging | Out-Null
try {
    $isolatedArgs = @()
    if ($ArtifactsDirectory) { $isolatedArgs = @('--artifacts-path', [System.IO.Path]::GetFullPath($ArtifactsDirectory)) }
    & dotnet publish $project -c Release -f net9.0 --self-contained false -p:UseAppHost=false -p:RuntimeIdentifier= -p:Version=1.3.0 -p:InformationalVersion=1.3.0-screen-size -p:IncludeSourceRevisionInInformationalVersion=false --nologo -o $staging @isolatedArgs
    if ($LASTEXITCODE -ne 0) { throw "SCREEN server publish failed: $LASTEXITCODE" }
    foreach ($name in 'Chat.Server.dll','Chat.Server.deps.json','Chat.Server.runtimeconfig.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $staging $name) -PathType Leaf)) { throw "Missing deployment file: $name" }
    }
    if ((Test-Path -LiteralPath (Join-Path $staging 'Chat.Server.exe')) -or (Test-Path -LiteralPath (Join-Path $staging 'Chat.Server'))) { throw 'Unexpected apphost in portable release.' }
    $runtime = Get-Content -Raw -LiteralPath (Join-Path $staging 'Chat.Server.runtimeconfig.json') | ConvertFrom-Json
    if ($runtime.runtimeOptions.tfm -ne 'net9.0' -or $runtime.runtimeOptions.framework.name -ne 'Microsoft.NETCore.App') { throw 'Expected framework-dependent .NET 9 output.' }
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'SCREEN-DEPLOY.md') -Destination (Join-Path $staging 'DEPLOY.md')
    $manifest = @(Get-ChildItem -LiteralPath $staging -File -Recurse | Sort-Object FullName | ForEach-Object {
        [ordered]@{ file=$_.FullName.Substring($staging.Length + 1).Replace('\','/'); sha256=(Get-FileHash -Algorithm SHA256 -LiteralPath $_.FullName).Hash; bytes=$_.Length }
    })
    [ordered]@{ build='1.3.0-screen-size'; configuration='Release'; framework='net9.0'; selfContained=$false; useAppHost=$false; sourceProject=$project; publishedUtc=[DateTime]::UtcNow.ToString('o'); files=$manifest } | ConvertTo-Json -Depth 5 | Set-Content -Encoding utf8 (Join-Path $staging 'build-manifest.json')
    New-Item -ItemType Directory -Path $OutputDirectory -Force | Out-Null
    # Merge only freshly published files; retain unrelated user files. The manifest is the package allowlist.
    foreach ($entry in $manifest) {
        $destination = Join-Path $OutputDirectory $entry.file
        New-Item -ItemType Directory -Path (Split-Path $destination -Parent) -Force | Out-Null
        Copy-Item -LiteralPath (Join-Path $staging $entry.file) -Destination $destination -Force
    }
    Copy-Item -LiteralPath (Join-Path $staging 'build-manifest.json') -Destination (Join-Path $OutputDirectory 'build-manifest.json') -Force
    # Final publish output also refreshes the repository handoff copy.
    & (Join-Path $PSScriptRoot 'sync-server-output.ps1') -SourceDirectory $staging -Configuration 'Release'
    Write-Host "Published SCREEN server 1.3.0-screen-size: $OutputDirectory"
    Write-Host "Run: dotnet `"$(Join-Path $OutputDirectory 'Chat.Server.dll')`" --host 0.0.0.0 --port 9000"
}
finally {
    # Only remove the unique temporary staging directory created by this invocation, never the user's output directory.
    $expectedParent = [System.IO.Path]::GetFullPath([System.IO.Path]::GetTempPath()).TrimEnd('\','/')
    if ((Split-Path $staging -Parent).TrimEnd('\','/') -ne $expectedParent -or (Split-Path $staging -Leaf) -notmatch '^screen-server-publish-[0-9a-f]{32}$') { throw "Refusing unexpected staging cleanup path: $staging" }
    Remove-Item -LiteralPath $staging -Recurse -Force
}
