param([string]$Root='artifacts/voice-export-20261211')
$ErrorActionPreference='Stop'
$rootPath=(Resolve-Path -LiteralPath $Root).Path
$all=@(0..3 | ForEach-Object { $shardRecords=Get-Content -LiteralPath (Join-Path $rootPath ('results-{0:D2}.json' -f $_)) -Raw -Encoding UTF8 | ConvertFrom-Json; foreach($record in $shardRecords){$record} })
$auditData=Get-Content -LiteralPath (Join-Path $rootPath 'results-shared-audit.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$audit=$auditData[0]
$all += $audit
$clips=@($all | Where-Object record_type -eq 'clip')
$good=@($clips | Where-Object { $_.status -in 'ok','duration_mismatch' })
$assets=Get-Content -LiteralPath (Join-Path $rootPath 'voice-assets.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$bundles=Get-Content -LiteralPath (Join-Path $rootPath 'disk-map.json') -Raw -Encoding UTF8 | ConvertFrom-Json
$paths=@{}; foreach($c in $good){$paths[$c.asset_path]=$true}
$missing=@($assets | Where-Object { !$paths.ContainsKey($_.asset_path) } | Select-Object id,asset_path,bundle_id)
$failed=@($all | Where-Object { $_.status -in 'failed','duration_mismatch' })
$files=@($good.file | Sort-Object -Unique)
$missingFiles=@($files | Where-Object { !(Test-Path -LiteralPath (Join-Path $rootPath $_) -PathType Leaf) })
$complete=@($all | Where-Object record_type -eq 'bundle_complete')
$summary=[ordered]@{
 sharedBundleAudit=$audit; generatedAt=[DateTimeOffset]::Now.ToString('o'); source='Local offline AssetStudio AudioClipConverter/FMOD only'; expectedBundles=$bundles.Count; completedBundles=$complete.Count; expectedLogicalAssets=$assets.Count; successfulClipRecords=$good.Count; successfulDistinctClipObjects=@($good | ForEach-Object { '{0}/{1}' -f $_.index,$_.pathID } | Sort-Object -Unique).Count; coveredLogicalAssets=$assets.Count-$missing.Count; missingLogicalAssets=$missing; wavFiles=$files.Count; wavBytes=($good | Measure-Object bytes -Sum).Sum; totalSeconds=($good | Measure-Object seconds -Sum).Sum; languages=@($good | Group-Object language | ForEach-Object { [ordered]@{language=$_.Name;clips=$_.Count;seconds=($_.Group | Measure-Object seconds -Sum).Sum;bytes=($_.Group | Measure-Object bytes -Sum).Sum} }); sourceCompression=@($good | Group-Object sourceCompression | ForEach-Object { [ordered]@{format=$_.Name;clips=$_.Count} }); silentClips=@($good | Where-Object silent); collisions=@($good | Where-Object collision); errors=$failed; missingOutputFiles=$missingFiles; nullContainerPaths=@($complete | Where-Object { $_.nullContainerPaths.Count -gt 0 } | Select-Object index,bundle,nullContainerPaths)
}
$utf8=New-Object System.Text.UTF8Encoding($false)
[System.IO.File]::WriteAllText((Join-Path $rootPath 'results.json'),(ConvertTo-Json -InputObject $all -Depth 30),$utf8)
[System.IO.File]::WriteAllText((Join-Path $rootPath 'export-summary.json'),(ConvertTo-Json -InputObject $summary -Depth 30),$utf8)
[pscustomobject]$summary | Select-Object expectedBundles,completedBundles,expectedLogicalAssets,successfulClipRecords,successfulDistinctClipObjects,coveredLogicalAssets,wavFiles,wavBytes,totalSeconds | ConvertTo-Json
Write-Output ('Errors={0} Missing={1} MissingFiles={2} Silent={3} Collisions={4}' -f $failed.Count,$missing.Count,$missingFiles.Count,$summary.silentClips.Count,$summary.collisions.Count)
if($complete.Count -ne $bundles.Count -or $missing.Count -gt 0 -or $missingFiles.Count -gt 0 -or $failed.Count -gt 0){exit 2}
