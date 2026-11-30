param([string]$Server = '')
if(!$Server){
    & dotnet build (Join-Path $PSScriptRoot 'ServerFixture/ServerFixture.csproj') -c Release --property:BaseOutputPath=out/bin/ --property:BaseIntermediateOutputPath=out/obj/ --nologo
    if($LASTEXITCODE -ne 0){throw 'Isolated server build failed'}
    $Server=Join-Path $PSScriptRoot 'ServerFixture/out/bin/Release/net9.0/Chat.Server.dll'
}
$ErrorActionPreference='Stop'
$out = Join-Path $PSScriptRoot 'out'
New-Item -ItemType Directory -Force (Join-Path $out 'transport'),(Join-Path $out 'checks') | Out-Null
# The host compiles only frozen DTO/typed compatibility sources. A private namespace copy
# compiles the actual transport into this isolated executable alongside production runtime.
Get-ChildItem (Join-Path $PSScriptRoot '../../*/Chat.Client/*.cs') | ForEach-Object {
    $text=[IO.File]::ReadAllText($_.FullName).Replace('namespace Chat.Client','namespace Logic.Network.Transport')
    [IO.File]::WriteAllText((Join-Path $out ('transport/'+$_.Name)),$text)
}
$text=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'BoardTransportCheck.cs')).Replace('using Chat.Client;','using Logic.Network.Transport;')
[IO.File]::WriteAllText((Join-Path $out 'checks/BoardTransportCheck.cs'),$text)
# Transport internals assertions belong to the real client, not the stable host facade.
$text=[IO.File]::ReadAllText((Join-Path $PSScriptRoot 'NicknameRetryCheck.cs'))
$text=$text.Substring(0,$text.IndexOf('        using (var hostHolder'))+'        return checks;'+[Environment]::NewLine+'    }'+[Environment]::NewLine+'}'
$text=$text.Replace('using Chat.Client;','using Logic.Network.Transport;')
[IO.File]::WriteAllText((Join-Path $out 'checks/NicknameRetryCheck.cs'),$text)
& dotnet build (Join-Path $PSScriptRoot 'Verify.csproj') -c Release --property:BaseOutputPath=out/bin/ --property:BaseIntermediateOutputPath=out/obj/ --nologo
if($LASTEXITCODE -ne 0){throw 'Isolated integration build failed'}
& dotnet (Join-Path $out 'bin/Release/net6.0/Verify.dll') ([IO.Path]::GetFullPath($Server))
if($LASTEXITCODE -ne 0){throw 'Isolated integration regression failed'}
