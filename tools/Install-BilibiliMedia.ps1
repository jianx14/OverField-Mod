#Requires -Version 5.1
<#
.SYNOPSIS
Install a verified ffmpeg executable into a game's UserData/BilibiliScreen directory.
.EXAMPLE
.\tools\Install-BilibiliMedia.ps1 -GameRoot 'D:\Games\Game' -SourcePath 'D:\Tools\ffmpeg.exe'
.EXAMPLE
.\tools\Install-BilibiliMedia.ps1 -GameRoot 'D:\Games\Game' -Download
.NOTES
-Download explicitly opts into HTTPS downloads from the gyan.dev distribution linked by ffmpeg.org.
The release ZIP and official same-origin SHA256 must agree before any executable is launched.
A same-origin checksum checks download integrity, not an independent publisher signature.
Only ffmpeg.exe is extracted. No PATH changes, credentials, NuGet, administrator rights or other files.
An existing different ffmpeg.exe requires -Force. PowerShell 5.1 and PowerShell 7 are supported.
#>
[CmdletBinding(DefaultParameterSetName = 'Local')]
param(
    [Parameter(Mandatory = $true)] [string] $GameRoot,
    [Parameter(Mandatory = $true, ParameterSetName = 'Local')] [string] $SourcePath,
    [Parameter(Mandatory = $true, ParameterSetName = 'Download')] [switch] $Download,
    [switch] $Force
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$zipUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip'
$hashUrl = 'https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip.sha256'

function Assert-NoReparse([string] $Path) {
    $cursor = [System.IO.Path]::GetFullPath($Path)
    while ($cursor) {
        if (Test-Path -LiteralPath $cursor) {
            $item = Get-Item -LiteralPath $cursor -Force
            if (($item.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0) {
                throw 'Refusing a path containing a symbolic link or junction.'
            }
        }
        $parent = [System.IO.Directory]::GetParent($cursor)
        if ($null -eq $parent) { break }
        $cursor = $parent.FullName
    }
}
function Test-Ffmpeg([string] $Executable) {
    $info = New-Object System.Diagnostics.ProcessStartInfo
    $info.FileName = $Executable
    $info.Arguments = '-version'
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.RedirectStandardOutput = $true
    $info.RedirectStandardError = $true
    $process = New-Object System.Diagnostics.Process
    $process.StartInfo = $info
    try {
        if (-not $process.Start()) { throw 'Unable to launch ffmpeg.' }
        $stdoutTask = $process.StandardOutput.ReadToEndAsync()
        $stderrTask = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(15000)) {
            $process.Kill()
            $process.WaitForExit()
            throw 'ffmpeg -version timed out.'
        }
        $text = $stdoutTask.GetAwaiter().GetResult()
        $null = $stderrTask.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0 -or $text -notmatch '(?m)^ffmpeg version [^\r\n]+') {
            throw 'The selected executable did not pass ffmpeg -version.'
        }
    }
    finally { $process.Dispose() }
}

if ($env:OS -ne 'Windows_NT') { throw 'This installer deploys Windows ffmpeg.exe only.' }
$root = [System.IO.Path]::GetFullPath($GameRoot)
if (-not (Test-Path -LiteralPath $root -PathType Container)) { throw 'GameRoot must be an existing game directory.' }
$targetDirectory = Join-Path $root 'UserData\BilibiliScreen'
$destination = Join-Path $targetDirectory 'ffmpeg.exe'
Assert-NoReparse $destination
$stage = Join-Path $targetDirectory ('.ffmpeg-install-' + [guid]::NewGuid().ToString('N'))
$expectedStage = [System.IO.Path]::GetFullPath($stage)
$null = New-Item -ItemType Directory -Path $stage -Force
try {
    $candidate = Join-Path $stage 'ffmpeg.exe'
    if ($PSCmdlet.ParameterSetName -eq 'Download') {
        # TLS 1.2 is required on older Windows PowerShell installations.
        $previousTls = [Net.ServicePointManager]::SecurityProtocol
        try {
            [Net.ServicePointManager]::SecurityProtocol = $previousTls -bor [Net.SecurityProtocolType]::Tls12
            $archive = Join-Path $stage 'ffmpeg.zip'
            $checksum = Join-Path $stage 'ffmpeg.sha256'
            Invoke-WebRequest -Uri $hashUrl -OutFile $checksum -UseBasicParsing -TimeoutSec 180
            Invoke-WebRequest -Uri $zipUrl -OutFile $archive -UseBasicParsing -TimeoutSec 600
        }
        finally { [Net.ServicePointManager]::SecurityProtocol = $previousTls }
        $officialHash = [System.IO.File]::ReadAllText($checksum).Trim()
        # Official .sha256 currently contains only the 64-digit digest; tolerate sha256sum format.
        if ($officialHash -notmatch '\A([0-9a-fA-F]{64})(?:\s+\*?[^\r\n]+)?\z') { throw 'Official SHA256 file is malformed.' }
        $expectedHash = $Matches[1]
        $actualHash = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash
        if ($actualHash -ne $expectedHash) { throw 'Official SHA256 verification failed; nothing was installed. Retry in case the release changed during download.' }
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [System.IO.Compression.ZipFile]::OpenRead($archive)
        try {
            $entries = @($zip.Entries | Where-Object { $_.FullName -match '\A[^/\\]+/bin/ffmpeg\.exe\z' })
            if ($entries.Count -ne 1 -or $entries[0].Length -lt 1024 -or $entries[0].Length -gt 536870912) {
                throw 'The verified ZIP does not contain exactly one expected ffmpeg executable.'
            }
            # Extract a single entry to our literal controlled name, never archive paths.
            [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $candidate)
        }
        finally { $zip.Dispose() }
    }
    else {
        $source = [System.IO.Path]::GetFullPath($SourcePath)
        Assert-NoReparse $source
        if (-not (Test-Path -LiteralPath $source -PathType Leaf)) { throw 'SourcePath must point to an existing ffmpeg.exe.' }
        Copy-Item -LiteralPath $source -Destination $candidate
    }
    Test-Ffmpeg $candidate
    $candidateHash = (Get-FileHash -LiteralPath $candidate -Algorithm SHA256).Hash
    Assert-NoReparse $destination
    if (Test-Path -LiteralPath $destination) {
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf)) { throw 'The ffmpeg destination is not a regular file.' }
        if ((Get-FileHash -LiteralPath $destination -Algorithm SHA256).Hash -eq $candidateHash) {
            Test-Ffmpeg $destination
            Write-Output "ffmpeg is already installed and verified: $destination"
            return
        }
        if (-not $Force) { throw 'A different ffmpeg.exe already exists. Use -Force to replace only that file.' }
        # Atomic replacement on the same volume. No unrelated file is touched.
        [System.IO.File]::Replace($candidate, $destination, $null)
    }
    else { [System.IO.File]::Move($candidate, $destination) }
    Write-Output "Installed ffmpeg (verified with -version): $destination"
    Write-Output "SHA256: $candidateHash"
}
finally {
    # Delete only this invocation's literal staging directory, after checking its resolved identity.
    if ([System.IO.Path]::GetFullPath($stage) -ne $expectedStage -or
        [System.IO.Path]::GetDirectoryName($expectedStage) -ne [System.IO.Path]::GetFullPath($targetDirectory)) {
        throw 'Refusing to clean an unexpected staging path.'
    }
    if (Test-Path -LiteralPath $stage) {
        Assert-NoReparse $stage
        $redirectedChildren = @(Get-ChildItem -LiteralPath $stage -Recurse -Force | Where-Object {
            ($_.Attributes -band [System.IO.FileAttributes]::ReparsePoint) -ne 0
        })
        if ($redirectedChildren.Count -gt 0) { throw 'Refusing to clean a redirected staging path.' }
        Remove-Item -LiteralPath $expectedStage -Recurse -Force
    }
}
