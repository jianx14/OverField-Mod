param([string]$Destination)
$ErrorActionPreference='Stop'
$source=$PSScriptRoot
if(-not $Destination){$Destination=Join-Path $source '../../../artifacts/scene-export-20261123/UnityProject'}
New-Item -ItemType Directory -Force $Destination | Out-Null
# Intended for a fresh destination; never removes user files or historical source evidence.
foreach($name in @('Assets','Packages','ProjectSettings')){
 $dir=Join-Path $source $name
 if(Test-Path -LiteralPath $dir){
  & robocopy $dir (Join-Path $Destination $name) /E /XD Library Temp Logs obj bin Extracted /XF '*.dll' '*.pdb' '*.csproj' '*.blend1' Extracted.meta ExtractedScene.prefab ExtractedScene.prefab.meta /R:1 /W:1 /NFL /NDL /NJH /NJS
  if($LASTEXITCODE -ge 8){throw "Project copy failed for $name, robocopy code $LASTEXITCODE"}
 }
}
# A small extracted skybox or other genuine FBX-scene dependency must survive exclusion of failed native assets.
$validation=Join-Path $source 'Evidence/validation-result.json'
if(Test-Path -LiteralPath $validation){
 $record=Get-Content -LiteralPath $validation -Raw | ConvertFrom-Json
 foreach($relative in $record.inputs){
  if($relative -like 'Assets/Extracted/*' -and $relative -notmatch '\.\.'){
   $file=Join-Path $source $relative
   if(Test-Path -LiteralPath $file){$target=Join-Path $Destination $relative;New-Item -ItemType Directory -Force (Split-Path -Parent $target) | Out-Null;Copy-Item -LiteralPath $file -Destination $target -Force;if(Test-Path -LiteralPath ($file+'.meta')){Copy-Item -LiteralPath ($file+'.meta') -Destination ($target+'.meta') -Force}}
  }
 }
 if(Test-Path -LiteralPath (Join-Path $source 'Assets/Extracted.meta')){Copy-Item -LiteralPath (Join-Path $source 'Assets/Extracted.meta') -Destination (Join-Path $Destination 'Assets/Extracted.meta') -Force}
}
$evidence=Join-Path $Destination 'Evidence'
New-Item -ItemType Directory -Force $evidence | Out-Null
$allowed=@('fbx-result.json','material-repair-result.json','validation-result.json','preview-result.json','polish-result.json','native-result.json','native-play-result.json','editor-startup.json','compile-unity6.log','scene-preview.png','scene-preview-2.png','scene-preview-3.png')
foreach($name in $allowed){$path=Join-Path (Join-Path $source 'Evidence') $name;if(Test-Path -LiteralPath $path){$item=Get-Item -LiteralPath $path;if($item.Length -le 20MB){Copy-Item -LiteralPath $path -Destination (Join-Path $evidence $name) -Force}}}
foreach($name in @('README.md','Run-Export.ps1','Package-Project.ps1','DELIVERY.md')){$path=Join-Path $source $name;if(Test-Path -LiteralPath $path){Copy-Item -LiteralPath $path -Destination (Join-Path $Destination $name) -Force}}
Write-Output "Partial static FBX project packaged at $Destination"
