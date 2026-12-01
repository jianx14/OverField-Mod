param(
    [string]$ModulePath,
    [string]$BeforePath
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$ModulePath) { $ModulePath = Join-Path $repo 'GameMods/Mods/EmojiModule.dll' }
# Read metadata only; loading Unity/IL2CPP types outside the game is unnecessary.
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $repo 'libs/Mono.Cecil.dll')))
function Get-FactoryCalls([string]$Path) {
    $assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $Path).Path)
    try {
        $calls = @()
        foreach ($type in $assembly.MainModule.GetTypes()) {
            foreach ($method in $type.Methods) {
                if (!$method.HasBody) { continue }
                foreach ($instruction in $method.Body.Instructions) {
                    $target = $instruction.Operand
                    if ($target -is [Mono.Cecil.MethodReference] -and $target.Name -eq 'GetItemGameObject' -and $target.DeclaringType.Namespace -eq 'Il2CppInutan') {
                        $calls += "$($method.FullName) -> $($target.FullName)"
                    }
                }
            }
        }
        return @{ Version = $assembly.Name.Version.ToString(); Calls = $calls }
    }
    finally { $assembly.Dispose() }
}
if ($BeforePath) {
    $before = Get-FactoryCalls $BeforePath
    if ($before.Calls.Count -lt 2) { throw 'Negative control must contain both unsafe native list factory calls' }
    Write-Output "PASS negative control $($before.Version): detects $($before.Calls.Count) unsafe calls"
    $before.Calls | ForEach-Object { Write-Output "  $_" }
}
$after = Get-FactoryCalls $ModulePath
if ($after.Calls.Count -ne 0) { throw ('Native render hooks must use their supplied root, not the list factory: ' + ($after.Calls -join '; ')) }
Write-Output "PASS module $($after.Version): no native list factory calls (including compiler-generated closures)"
Write-Output 'This regression check does not execute Unity or verify in-game layout.'
