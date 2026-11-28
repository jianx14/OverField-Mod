$ErrorActionPreference = 'Stop'
$csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319/csc.exe'
if (!(Test-Path -LiteralPath $csc)) { $csc = Join-Path $env:WINDIR 'Microsoft.NET/Framework/v4.0.30319/csc.exe' }
if (!(Test-Path -LiteralPath $csc)) { throw 'Windows .NET Framework 4.x compiler is required.' }
$live = Join-Path $PSScriptRoot 'OverField.ServerLauncher.exe'
$output = Join-Path $PSScriptRoot 'OverField.ServerLauncher.next.exe'
& $csc /nologo /codepage:65001 /target:winexe /platform:anycpu /optimize+ /utf8output "/out:$output" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /reference:System.Management.dll (Join-Path $PSScriptRoot 'Launcher/Launcher.cs') (Join-Path $PSScriptRoot 'Launcher/OperationsService.cs') (Join-Path $PSScriptRoot 'Launcher/MailPanel.cs') (Join-Path $PSScriptRoot 'Launcher/ContentPanel.cs')
if ($LASTEXITCODE -ne 0) { throw 'Launcher build failed.' }
$running = @(Get-Process -Name OverField.ServerLauncher -ErrorAction SilentlyContinue | Where-Object { $_.Path -eq $live })
if ($running.Count -eq 0) { Copy-Item -LiteralPath $output -Destination $live -Force; Write-Host "Launcher built and installed: $live" }
else { Write-Host "Launcher built: $output. Close the current launcher before copying it to $live; running services stay active." }
