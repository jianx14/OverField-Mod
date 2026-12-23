$ErrorActionPreference = 'Stop'
# Independent linked-source harness: no ProjectReference and no mod build/copy targets.
& dotnet build (Join-Path $PSScriptRoot 'Verify.csproj') -c Release --property:BaseOutputPath=out/bin/ --property:BaseIntermediateOutputPath=out/obj/ --nologo
if ($LASTEXITCODE -ne 0) { throw 'Reconnect harness build failed' }
& dotnet (Join-Path $PSScriptRoot 'out/bin/Release/net6.0/Verify.dll')
if ($LASTEXITCODE -ne 0) { throw 'Reconnect verification failed' }
