$ErrorActionPreference = 'Stop'
$installer = Join-Path $PSScriptRoot 'Install-OFSFClient.ps1'
if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'client/OverField.PrivateServer.dll'))) {
    throw 'Build ClientRedirect/ClientRedirect.csproj before running this test.'
}
$root = Join-Path ([IO.Path]::GetTempPath()) ('ofsf-install-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
$passed = 0
function Put([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Path (Split-Path -Parent $Path) -Force | Out-Null
    [IO.File]::WriteAllText($Path, $Text)
}
function Check([bool]$Condition, [string]$Message) {
    if (!$Condition) { throw "FAIL: $Message" }
}
function New-Client([string]$Name, [switch]$Loader) {
    $game = Join-Path $root "$Name/Client"
    Put (Join-Path $game 'launcher.exe') 'original-exe'
    Put (Join-Path $game 'GameAssembly.dll') 'original-assembly'
    Put (Join-Path $game 'launcher_Data/data.unity3d') 'private-settings'
    Put (Join-Path $game 'launcher_Data/assets/keep.bundle') 'shared-bundle'
    Put (Join-Path $game '.of-private-client.json') '{"format":1,"instance":"fixture-instance","layout":2,"source":"official"}'
    Put (Join-Path (Split-Path -Parent $game) 'client-config.json') '{"format":1,"instance":"fixture-instance","layout":2,"url":"https://private.example"}'
    if ($Loader) {
        Put (Join-Path $game 'MelonLoader/loader.dll') 'existing-loader'
        Put (Join-Path $game 'winhttp.dll') 'existing-proxy'
    }
    return $game
}
function Fingerprints([string]$Game) {
    $result = @{}
    foreach ($relative in @('launcher.exe','GameAssembly.dll','launcher_Data/data.unity3d','launcher_Data/assets/keep.bundle','.of-private-client.json','../client-config.json')) {
        $result[$relative] = (Get-FileHash -LiteralPath (Join-Path $Game $relative) -Algorithm SHA256).Hash
    }
    return $result
}
function Check-Fingerprints([string]$Game, [hashtable]$Before) {
    $after = Fingerprints $Game
    foreach ($key in $Before.Keys) { Check ($Before[$key] -eq $after[$key]) "Protected fingerprint changed: $key" }
}
function Reject([scriptblock]$Action, [string]$Message, [string]$ExpectedError) {
    $rejected = $false
    try { & $Action } catch {
        $rejected = $true
        if ($ExpectedError) { Check ($_.Exception.Message -like "*$ExpectedError*") "Unexpected rejection: $($_.Exception.Message)" }
    }
    Check $rejected $Message
}
try {
    $source = Join-Path $root 'mod-source'
    Put (Join-Path $source 'MelonLoader/loader.dll') 'source-loader'
    Put (Join-Path $source 'MelonLoader/source-runtime.dll') 'source-runtime'
    Put (Join-Path $source 'Mods/keep.dll') 'source-plugin'
    Put (Join-Path $source 'Mods/new.dll') 'new-plugin'
    Put (Join-Path $source 'Mods/OverField.PrivateServer.dll') 'obsolete-redirect'
    Put (Join-Path $source 'Plugins/plugin.dll') 'plugin'
    Put (Join-Path $source 'UserLibs/library.dll') 'library'
    Put (Join-Path $source 'winhttp.dll') 'real-loader'
    Put (Join-Path $source 'UserData/accounts.json') 'DO-NOT-COPY-ACCOUNT'
    Put (Join-Path $source 'UserData/private-server.json') '{"OldAccount":"DO-NOT-COPY"}'
    Put (Join-Path $source 'launcher.exe') 'wrong-source-exe'
    Put (Join-Path $source 'launcher_Data/overwrite.bundle') 'DO-NOT-COPY-BUNDLE'
    Put (Join-Path $source 'Mods/no.bundle') 'DO-NOT-COPY-BUNDLE'
    $game = New-Client 'with-source' -Loader
    Put (Join-Path $game 'Mods/keep.dll') 'existing-plugin'
    Put (Join-Path $game 'Mods/OverField.PrivateServer.dll') 'previous-redirect'
    Put (Join-Path $game 'UserData/accounts.json') 'existing-account'
    $oldConfig = '{"Enabled":true,"LoginBackend":"Lolo","AutoLogin":true,"TunnelEnabled":true,"SkipHotUpdate":true,"SandboxGacha":true,"DisableGuides":true,"HideErrorOverlay":true,"Custom":{"keep":42}}'
    Put (Join-Path $game 'UserData/private-server.json') $oldConfig
    $before = Fingerprints $game
    & $installer -GameDirectory $game -ModSourceDirectory $source
    Check-Fingerprints $game $before
    $config = Get-Content -LiteralPath (Join-Path $game 'UserData/private-server.json') -Raw | ConvertFrom-Json
    Check ($config.LoginBackend -ceq 'OFSFLauncher') 'Wrong login mode'
    foreach ($flag in @('Enabled','AutoLogin','TunnelEnabled','SkipHotUpdate','SandboxGacha','DisableGuides','HideErrorOverlay')) {
        Check ($config.$flag -is [bool] -and !$config.$flag) "$flag was not explicitly false"
    }
    Check ($config.Custom.keep -eq 42) 'Unknown config property lost'
    Check ((Get-Content -LiteralPath (Join-Path $game 'Mods/keep.dll') -Raw) -ceq 'existing-plugin') 'Existing plugin overwritten'
    Check ((Get-Content -LiteralPath (Join-Path $game 'MelonLoader/loader.dll') -Raw) -ceq 'existing-loader') 'Existing loader overwritten'
    Check (!(Test-Path -LiteralPath (Join-Path $game 'MelonLoader/source-runtime.dll'))) 'Source runtime mixed into existing loader'
    Check ((Get-Content -LiteralPath (Join-Path $game 'winhttp.dll') -Raw) -ceq 'existing-proxy') 'Existing proxy overwritten'
    Check ((Get-Content -LiteralPath (Join-Path $game 'UserData/accounts.json') -Raw) -ceq 'existing-account') 'Account overwritten'
    Check (!$config.PSObject.Properties['OldAccount']) 'Source account configuration copied'
    foreach ($relative in @('Mods/new.dll','Plugins/plugin.dll','UserLibs/library.dll','winhttp.dll')) {
        Check (Test-Path -LiteralPath (Join-Path $game $relative) -PathType Leaf) "Missing copied file $relative"
    }
    Check (!(Test-Path -LiteralPath (Join-Path $game 'Mods/no.bundle'))) 'Bundle copied'
    $backup = @(Get-ChildItem -LiteralPath (Join-Path $game 'UserData') -Filter 'private-server.json.*.bak')
    Check ($backup.Count -eq 1) 'Config backup missing'
    Check ((Get-Content -LiteralPath $backup[0].FullName -Raw) -ceq $oldConfig) 'Config backup content changed'
    $backup = @(Get-ChildItem -LiteralPath (Join-Path $game 'Mods') -Filter 'OverField.PrivateServer.dll.*.bak')
    Check ($backup.Count -eq 1) 'Redirect backup missing'
    Check ((Get-Content -LiteralPath $backup[0].FullName -Raw) -ceq 'previous-redirect') 'Redirect backup wrong'
    Check ((Get-FileHash -LiteralPath (Join-Path $game 'Mods/OverField.PrivateServer.dll')).Hash -eq (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot 'client/OverField.PrivateServer.dll')).Hash) 'Wrong redirect DLL installed'
    $passed++

    $fresh = New-Client 'fresh-source'
    & $installer -GameDirectory $fresh -ModSourceDirectory $source
    Check (!(Test-Path -LiteralPath (Join-Path $fresh 'UserData/accounts.json'))) 'Old source account imported into fresh target'
    Check ((Get-Content -LiteralPath (Join-Path $fresh 'winhttp.dll') -Raw) -ceq 'real-loader') 'Real winhttp loader not copied'
    $passed++

    $existing = New-Client 'existing' -Loader
    $before = Fingerprints $existing
    Push-Location -LiteralPath $root
    try { & $installer -GameDirectory '.\existing\Client\' } finally { Pop-Location }
    Check-Fingerprints $existing $before
    Check ((Get-Content -LiteralPath (Join-Path $existing 'UserData/private-server.json') -Raw | ConvertFrom-Json).LoginBackend -ceq 'OFSFLauncher') 'Existing-loader mode failed'
    $passed++

    $direct = New-Client 'direct' -Loader
    $before = Fingerprints $direct
    $mainInstaller = Join-Path $PSScriptRoot 'Install-Client.ps1'
    Reject { & $mainInstaller -GameDirectory $direct -LoginBackend OFSFDirect -BaseUrl 'http://private.example:18443' } 'Direct mode accepted insecure HTTP'
    Check (!(Test-Path -LiteralPath (Join-Path $direct 'UserData'))) 'Invalid direct endpoint changed files'
    & $mainInstaller -GameDirectory $direct -LoginBackend OFSFDirect -BaseUrl 'https://private.example:18443'
    $directConfig = Get-Content -LiteralPath (Join-Path $direct 'UserData/private-server.json') -Raw | ConvertFrom-Json
    Check ($directConfig.Enabled -and $directConfig.AutoLogin -and $directConfig.LoginBackend -ceq 'OFSFDirect') 'Direct mode flags incorrect'
    Check ($directConfig.OFSFEndpoint -ceq 'https://private.example:18443') 'Direct endpoint not configured'
    Check (!$directConfig.TunnelEnabled -and !$directConfig.SandboxGacha -and !$directConfig.DisableGuides -and !$directConfig.HideErrorOverlay) 'Lolo extensions not disabled'
    Check-Fingerprints $direct $before
    Check (!(Test-Path -LiteralPath (Join-Path $direct 'UserData/ofsf-account.json'))) 'Installer wrote credentials'
    $passed++

    $official = New-Client 'official' -Loader
    Remove-Item -LiteralPath (Join-Path $official '.of-private-client.json')
    Reject { & $installer -GameDirectory $official -ModSourceDirectory $source } 'Official directory without marker accepted'
    Check (!(Test-Path -LiteralPath (Join-Path $official 'Mods'))) 'Rejected official directory modified'
    $passed++

    $mismatch = New-Client 'mismatch' -Loader
    Put (Join-Path (Split-Path -Parent $mismatch) 'client-config.json') '{"instance":"different"}'
    Reject { & $installer -GameDirectory $mismatch } 'Mismatched instance accepted'
    Put (Join-Path (Split-Path -Parent $mismatch) 'client-config.json') '{"instance":""}'
    Put (Join-Path $mismatch '.of-private-client.json') '{"instance":""}'
    Reject { & $installer -GameDirectory $mismatch } 'Empty instances accepted'
    Check (!(Test-Path -LiteralPath (Join-Path $mismatch 'UserData'))) 'Rejected marker case modified'
    $passed++

    $noLoader = New-Client 'no-loader'
    Reject { & $installer -GameDirectory $noLoader } 'Missing loader accepted'
    Reject { & $installer -GameDirectory $game -ModSourceDirectory $game } 'Identical paths accepted'
    Reject { & $installer -GameDirectory $game -ModSourceDirectory (Split-Path -Parent $game) } 'Nested paths accepted'
    $passed++

    $broken = New-Client 'broken-config'
    foreach ($invalid in @('{broken', '[]', 'null', '"text"')) {
        Put (Join-Path $broken 'UserData/private-server.json') $invalid
        Reject { & $installer -GameDirectory $broken -ModSourceDirectory $source } 'Malformed config accepted'
        Check (!(Test-Path -LiteralPath (Join-Path $broken 'MelonLoader'))) 'Loader copied before malformed config rejection'
        Check (!(Test-Path -LiteralPath (Join-Path $broken 'Mods'))) 'Mods copied before malformed config rejection'
        Check ((Get-Content -LiteralPath (Join-Path $broken 'UserData/private-server.json') -Raw) -ceq $invalid) 'Malformed config overwritten'
    }
    $incomplete = New-Client 'incomplete-loader'
    Put (Join-Path $incomplete 'MelonLoader/loader.dll') 'partial-loader'
    Reject { & $installer -GameDirectory $incomplete -ModSourceDirectory $source } 'Incomplete loader accepted' 'Incomplete target loader'
    Check (!(Test-Path -LiteralPath (Join-Path $incomplete 'winhttp.dll'))) 'Incomplete loader was silently mixed'
    $passed++

    $running = New-Client 'running' -Loader
    $script:fakeRunningExe = Join-Path $running 'launcher.exe'
    function Get-Process {
        param([string]$Name, $ErrorAction)
        if ($Name -eq 'launcher') { [pscustomobject]@{ Path = $script:fakeRunningExe } }
    }
    try {
        Reject { & $installer -GameDirectory $running -ModSourceDirectory $source } 'Running target accepted' 'Exit OverField'
        Check (!(Test-Path -LiteralPath (Join-Path $running 'Mods'))) 'Running target was modified'
        $script:fakeRunningExe = Join-Path $source 'launcher.exe'
        Reject { & $installer -GameDirectory $running -ModSourceDirectory $source } 'Running source accepted' 'Exit OverField'
        Check (!(Test-Path -LiteralPath (Join-Path $running 'UserData'))) 'Running source rejection modified target'
    } finally {
        Remove-Item -LiteralPath Function:Get-Process
        Remove-Variable -Name fakeRunningExe -Scope Script
    }
    $passed++

    # Junctions need no symbolic-link privilege on Windows.
    if ($env:OS -eq 'Windows_NT') {
        $linked = New-Client 'linked' -Loader
        $linkPath = Join-Path $linked 'Mods'
        New-Item -ItemType Junction -Path $linkPath -Target (Join-Path $source 'Mods') | Out-Null
        try { Reject { & $installer -GameDirectory $linked -ModSourceDirectory $source } 'Target reparse point accepted' }
        finally { [IO.Directory]::Delete($linkPath) }
        $sourceLink = Join-Path $source 'Plugins/link'
        New-Item -ItemType Junction -Path $sourceLink -Target (Join-Path $source 'UserData') | Out-Null
        try { Reject { & $installer -GameDirectory $linked -ModSourceDirectory $source } 'Source reparse point accepted' }
        finally { [IO.Directory]::Delete($sourceLink) }
        Check (!(Test-Path -LiteralPath (Join-Path $linked 'UserData'))) 'Reparse rejection modified client'
        $passed++
    }
    Write-Output "PASS: $passed OF_SF synthetic scenarios; mode flags, plugin/account preservation, protected fingerprints, backups, marker/path/reparse rejection."
} finally {
    # This absolute path was created by this test with a random, fixed prefix.
    if ($root -and (Split-Path -Leaf $root) -like 'ofsf-install-test-*') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
