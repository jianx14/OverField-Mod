param(
 [ValidateSet('Native','NativePlay','ImportFbx','Validate','CreateSmokeScene')][string]$Mode='ImportFbx',
 [string]$FbxSource='',
 [string]$Unity='C:/Program Files/Unity/Hub/Editor/6000.0.23f1/Editor/Unity.exe'
)
$ErrorActionPreference='Stop'
$project=$PSScriptRoot
$evidence=Join-Path $project 'Evidence'
New-Item -ItemType Directory -Force $evidence | Out-Null
$log=Join-Path $evidence ($Mode+'-unity.log')
$arguments='-batchmode -nographics -projectPath "'+$project+'" -executeMethod SceneExport.'+$Mode+' -logFile "'+$log+'"'
if($FbxSource){$arguments+=' -fbxSource "'+(Resolve-Path -LiteralPath $FbxSource).Path+'"'}
$p=Start-Process -FilePath $Unity -ArgumentList $arguments -PassThru -Wait
Write-Output ('Unity exit code: '+$p.ExitCode)
Write-Output ('Unity log: '+$log)
exit $p.ExitCode
