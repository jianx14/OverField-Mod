[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)]
    [ValidateSet('InitMail','SendMail','CheckContent','PublishContent')][string]$Action,
    [string]$InputFile,
    [string]$RequestId
)
$ErrorActionPreference = 'Stop'
$tools = Join-Path $PSScriptRoot 'runtime-tools'
$tokenPath = Join-Path $tools 'mail-admin.token.txt'
$lolo = Join-Path $PSScriptRoot 'Lolo'
if ($Action -eq 'InitMail') {
    if (!(Test-Path -LiteralPath $tokenPath)) {
        New-Item -ItemType Directory -Path $tools -Force | Out-Null
        $bytes = New-Object byte[] 32
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($bytes) } finally { $rng.Dispose() }
        [Convert]::ToBase64String($bytes) | Set-Content -LiteralPath $tokenPath -Encoding ASCII -NoNewline
    }
    Write-Output 'Local mail administration is configured. Start the new server with Start-Server.ps1 to enable it. The token stays on this machine.'
    return
}
if (!$InputFile -or !(Test-Path -LiteralPath $InputFile -PathType Leaf)) { throw '-InputFile must name an existing UTF-8 JSON file.' }
$inputPath = (Resolve-Path -LiteralPath $InputFile).Path
$config = Get-Content -LiteralPath (Join-Path $lolo 'config.json') -Raw -Encoding UTF8 | ConvertFrom-Json
if ($Action -eq 'SendMail') {
    if (!(Test-Path -LiteralPath $tokenPath)) { throw 'Run -Action InitMail, then start the new server with Start-Server.ps1 first.' }
    $token = (Get-Content -LiteralPath $tokenPath -Raw -Encoding ASCII).Trim()
    if ($token.Length -lt 32) { throw 'Invalid local administrator token.' }
    $body = Get-Content -LiteralPath $inputPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($RequestId) { $body | Add-Member -NotePropertyName request_id -NotePropertyValue $RequestId -Force }
    if (!$body.request_id) { throw 'Specify a stable request_id in the JSON or -RequestId. Reuse the same ID when retrying.' }
    $json = $body | ConvertTo-Json -Depth 16 -Compress
    $uri = 'http://127.0.0.1:{0}/admin/mail' -f [int]$config.HttpNet.InnerPort
    Invoke-RestMethod -Method Post -Uri $uri -Headers @{Authorization=('Bearer ' + $token)} -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes($json))
    return
}
$tool = Join-Path $lolo 'bin/server-content.exe'
if (!(Test-Path -LiteralPath $tool)) { throw 'Build the server tools with Build-Server.ps1 first.' }
# Relative resource/data paths are interpreted against Lolo, as in normal startup.
Push-Location $lolo
try {
    $toolArgs = @('-input', $inputPath, '-data-path', [string]$config.Resources.DataPath, '-resource-path', [string]$config.Resources.ResourcePath)
    if ($Action -eq 'CheckContent') { $toolArgs += '-check' }
    & $tool @toolArgs
    if ($LASTEXITCODE -ne 0) { throw 'Content validation/publication failed.' }
} finally { Pop-Location }
