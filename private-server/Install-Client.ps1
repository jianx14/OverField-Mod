param(
    [Parameter(Mandatory = $true)][string]$GameDirectory,
    [string]$BaseUrl = 'http://127.0.0.1:18080',
    [switch]$Disable,
    [switch]$StageWhileRunning,
    [ValidateSet('Lolo', 'OFSFLauncher', 'OFSFDirect')][string]$LoginBackend = 'Lolo'
)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDirectory).Path
if (!(Test-Path -LiteralPath (Join-Path $game 'MelonLoader'))) { throw 'MelonLoader directory not found. Select the actual game directory.' }
if (!(Test-Path -LiteralPath (Join-Path $game 'launcher.exe')) -or !(Test-Path -LiteralPath (Join-Path $game 'launcher_Data'))) { throw 'OverField launcher.exe and launcher_Data not found in the selected directory.' }
$uri = $null
if (![Uri]::TryCreate($BaseUrl, [UriKind]::Absolute, [ref]$uri) -or $uri.Scheme -notin @('http', 'https') -or $uri.UserInfo -or $uri.AbsolutePath -ne '/' -or $uri.Query -or $uri.Fragment) { throw 'BaseUrl must be an HTTP(S) origin, e.g. http://127.0.0.1:18080' }
if ($LoginBackend -eq 'OFSFDirect' -and $uri.Scheme -ne 'https') { throw 'OFSFDirect requires a verified HTTPS gateway origin; no files changed.' }
$gameExe = Join-Path $game 'launcher.exe'
if (Get-Process -Name 'launcher' -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $gameExe }) {
    if (!$StageWhileRunning) { throw 'Exit OverField first, or use -StageWhileRunning to stage for the next launch.' }
    Write-Warning 'Staging for next launch only. Exit and relaunch OverField after the local server starts.'
}
$configDirectory = Join-Path $game 'UserData'
$configPath = Join-Path $configDirectory 'private-server.json'
$config = @{}
if (Test-Path -LiteralPath $configPath) {
    $previous = Get-Content -LiteralPath $configPath -Raw | ConvertFrom-Json
    if ($null -eq $previous -or $previous.GetType() -ne [System.Management.Automation.PSCustomObject]) { throw 'Existing private-server.json must be a JSON object; no files changed.' }
    foreach ($property in $previous.PSObject.Properties) { $config[$property.Name] = $property.Value }
}
New-Item -ItemType Directory -Path $configDirectory -Force | Out-Null
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss-fff'
if (Test-Path -LiteralPath $configPath) { Copy-Item -LiteralPath $configPath -Destination "$configPath.$stamp.bak" }
if (!$Disable) {
    $dll = Join-Path $PSScriptRoot 'client/OverField.PrivateServer.dll'
    if (!(Test-Path -LiteralPath $dll)) { throw 'Build ClientRedirect/ClientRedirect.csproj first.' }
    $mods = Join-Path $game 'Mods'
    New-Item -ItemType Directory -Path $mods -Force | Out-Null
    $destination = Join-Path $mods 'OverField.PrivateServer.dll'
    if (Test-Path -LiteralPath $destination) { Copy-Item -LiteralPath $destination -Destination "$destination.$stamp.bak" }
    Copy-Item -LiteralPath $dll -Destination $destination
}
$config.LoginBackend = $LoginBackend
$config.Enabled = !$Disable -and $LoginBackend -ne 'OFSFLauncher'
$config.BaseUrl = $uri.GetLeftPart([UriPartial]::Authority)
if ($LoginBackend -eq 'OFSFDirect') {
    $config.OFSFEndpoint = $config.BaseUrl
    $config.AutoLogin = $true
    foreach ($flag in @('TunnelEnabled','SkipHotUpdate','SandboxGacha','DisableGuides','HideErrorOverlay')) { $config[$flag] = $false }
}
# Explicit flags also keep an older redirect DLL inert if restored from a backup.
if ($LoginBackend -eq 'OFSFLauncher') {
    foreach ($flag in @('AutoLogin','TunnelEnabled','SkipHotUpdate','SandboxGacha','DisableGuides','HideErrorOverlay')) { $config[$flag] = $false }
}
$config | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $configPath -Encoding utf8
Write-Host "LoginBackend=$LoginBackend; client redirect Enabled=$($config.Enabled); config=$configPath"
if ($LoginBackend -eq 'OFSFLauncher') {
    Write-Host 'Launch this prepared Client through OF_SF Launcher; its account, certificate and local gateway own login. BaseUrl is unused in this mode.'
} elseif ($LoginBackend -eq 'OFSFDirect') {
    Write-Host 'Set UserData/ofsf-account.json with endpoint, username and password. Launch the game through its usual MelonLoader entry; no OF_SF Launcher or local Lolo server is needed.'
} else {
    Write-Host 'Start the server first, then launch the game through its usual MelonLoader entry.'
}
