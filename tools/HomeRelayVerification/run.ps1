$ErrorActionPreference = 'Stop'
$serverProject = (Resolve-Path (Join-Path $PSScriptRoot '../../*/Chat.Server/Chat.Server.csproj')).Path
& dotnet build $serverProject -c Release -p:SyncServerOutput=false --nologo
if ($LASTEXITCODE -ne 0) { throw 'Server build failed' }
& dotnet build (Join-Path $PSScriptRoot 'Verify.csproj') -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'Verification build failed' }
$server = Join-Path (Split-Path $serverProject -Parent) 'bin/Release/net9.0/Chat.Server.dll'
& dotnet (Join-Path $PSScriptRoot 'bin/Release/net9.0/Verify.dll') $server
if ($LASTEXITCODE -ne 0) { throw 'Home relay verification failed' }
