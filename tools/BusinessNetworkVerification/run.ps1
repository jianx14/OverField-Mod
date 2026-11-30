$ErrorActionPreference='Stop'
& dotnet build (Join-Path $PSScriptRoot 'Verify.csproj') -c Release --property:BaseOutputPath=out/bin/ --property:BaseIntermediateOutputPath=out/obj/ --nologo
if($LASTEXITCODE -ne 0){throw 'Facade build failed'}
& dotnet build (Join-Path $PSScriptRoot 'Collectible/Fixture.csproj') -c Release --property:BaseOutputPath=out/bin/ --property:BaseIntermediateOutputPath=out/obj/ --nologo
if($LASTEXITCODE -ne 0){throw 'Collectible fixture build failed'}
& dotnet (Join-Path $PSScriptRoot 'out/bin/Release/net6.0/Verify.dll') (Join-Path $PSScriptRoot 'Collectible/out/bin/Release/net6.0/Fixture.dll')
if($LASTEXITCODE -ne 0){throw 'Facade verification failed'}
