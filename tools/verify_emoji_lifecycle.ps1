param([string]$ModulePath)
$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot -Parent
if (!$ModulePath) { $ModulePath = Join-Path $repo 'GameMods/Mods/EmojiModule.dll' }
[void][Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Join-Path $repo 'libs/Mono.Cecil.dll')))
$assembly = [Mono.Cecil.AssemblyDefinition]::ReadAssembly((Resolve-Path -LiteralPath $ModulePath).Path)
try {
    $native = $assembly.MainModule.Types | Where-Object FullName -eq 'EmojiModule.NativeChatIntegration'
    $runtime = $assembly.MainModule.Types | Where-Object FullName -eq 'EmojiModule.EmojiRuntime'
    if (!$native -or !$runtime) { throw 'Missing integration/runtime types' }
    $start = $runtime.Methods | Where-Object Name -eq 'Start'
    if (!($start.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.FullName -eq 'System.Threading.Tasks.Task' -and $_.Operand.Name -eq 'Run' })) { throw 'Startup must schedule the resource worker on Task.Run' }
    $hooks = ($native.Methods | Where-Object Name -eq 'Start').Body.Instructions
    if (!($hooks | Where-Object { $_.OpCode.Name -eq 'ldstr' -and $_.Operand -eq 'ShowExpressPage' })) { throw 'Missing per-open/per-category native page hook' }
    foreach ($methodName in @('Extend', 'Refresh')) {
        $method = $native.Methods | Where-Object Name -eq $methodName
        if (!($method.Body.Instructions | Where-Object { ($_.Operand -is [Mono.Cecil.FieldReference] -or $_.Operand -is [Mono.Cecil.MethodReference]) -and $_.Operand.Name -in @('_ExpressPageEmotionType', 'get__ExpressPageEmotionType') })) { throw "$methodName must distinguish the text-only grid" }
    }
    $apply = $runtime.Methods | Where-Object Name -eq 'ApplyResources'
    if ($apply.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.FullName -in @('EmojiModule.NativeChatIntegration', 'EmojiModule.EmojiRuntime') -and $_.Operand.Name -in @('Dispose', 'Reset', 'ClearImages') }) { throw 'Applying startup catalog must preserve existing messages and sprites' }
    $bubble = $assembly.MainModule.Types | Where-Object FullName -eq 'EmojiModule.NativeEmojiBubble'
    if (!$bubble) { throw 'Missing native head-bubble integration' }
    $show = $bubble.Methods | Where-Object Name -eq 'Show'
    if (!($show.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'Set_BubbleExpression' })) { throw 'Head emoji must use native bubble presentation' }
    foreach ($method in $bubble.Methods) {
        if ($method.HasBody -and ($method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -like 'Send*' })) { throw 'Native head-bubble integration must not send official chat packets' }
    }
    $cell = $native.Methods | Where-Object Name -eq 'CreateCell'
    if (!($cell.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'get_white' })) { throw 'Custom picker cells require a white background' }
    $append = $native.Methods | Where-Object Name -eq 'TryAppend'
    $preview = $native.Methods | Where-Object Name -eq 'PublishPreview'
    if (!$preview) { throw 'Missing native collapsed-chat preview' }
    foreach ($method in @($append, $preview)) {
        foreach ($field in @('PlayerID', 'PlayerHead', 'AvatarFrame')) {
            if (!($method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq "set_$field" })) { throw "$($method.Name) must populate $field" }
        }
    }
    if (!($preview.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.DeclaringType.FullName -eq 'Il2CppInutan.UIEventManager' -and $_.Operand.Name -eq 'SendEvent' })) { throw 'HUD preview must use its native event' }
    $identity = $assembly.MainModule.Types | Where-Object FullName -eq 'EmojiModule.NativeEmojiIdentity'
    if (!$identity) { throw 'Missing game identity resolver' }
    foreach ($method in $identity.Methods) {
        if ($method.HasBody -and ($method.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and ($_.Operand.Name -like 'Send*' -or $_.Operand.Name -eq 'TryParse') })) { throw 'Identity lookup must remain local and must not parse nicknames as player IDs' }
    }
    if (!($append.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'get_Scope' })) { throw 'Chat history must route by original message scope' }
    if ($append.Body.Instructions | Where-Object { $_.OpCode.Name -eq 'newarr' -and $_.Operand.FullName -eq 'Il2Cpp.eChatChannelType' }) { throw 'Do not mirror one message into nearby and world tabs' }
    $capture = $native.Methods | Where-Object Name -eq 'CaptureSendScope'
    if (!$capture) { throw 'Missing capture of sender tab before asynchronous send' }
    Write-Output 'PASS player ID, portrait and frame; native HUD preview; local identity; separate nearby/world history routing'
    $destination = $native.Methods | Where-Object Name -eq 'CaptureDestination'
    foreach ($field in @('_PrivatePlayerID', '_PrivatePlayerNickName')) {
        if (!($destination.Body.Instructions | Where-Object { $_.Operand.Name -eq "get_$field" })) { throw "Private target must be captured locally: $field" }
    }
    $private = $native.Methods | Where-Object Name -eq 'ResolvePrivate'
    if (!($private.Body.Instructions | Where-Object { $_.Operand.Name -eq 'get_PrivateChatDatas' })) { throw 'Private records need per-peer native history' }
    if ($private.Body.Instructions | Where-Object { $_.Operand.Name -eq 'get_ChatMessages' }) { throw 'Private records must not use public history' }
    foreach ($name in @('CapturePrivateHistory', 'RestorePrivateHistory')) {
        if (!($native.Methods | Where-Object Name -eq $name)) { throw "Missing private history preservation: $name" }
    }
    Write-Output 'PASS captured private target; per-peer history; official-history preservation hooks'
    $bubbleShows = 0
    $syncCalls = 0
    foreach ($type in $assembly.MainModule.GetTypes()) {
        foreach ($method in $type.Methods) {
            if (!$method.HasBody) { continue }
            foreach ($instruction in $method.Body.Instructions) {
                $operand = $instruction.Operand
                if ($instruction.OpCode.Name -eq 'ldstr' -and ($operand -match '\u5237\u65B0\u8868\u60C5' -or $operand -match '\u8BF7\u5207\u6362\u5230\u539F\u751F\u9891\u9053\u804A\u5929\u9875')) { throw "Obsolete refresh button/channel guard in $($method.FullName)" }
                if ($operand -is [Mono.Cecil.MethodReference]) {
                    if ($type.FullName -like 'EmojiModule.NativeChatIntegration*' -and $operand.Name -in @('SetPrivate', 'SendMessageNew')) { throw "Private presentation must not send official game requests: $operand" }
                    if ($operand.DeclaringType.FullName -eq 'EmojiModule.EmojiRuntime' -and $operand.Name -eq 'SyncResourcesAsync') { $syncCalls++ }
                    if ($operand.DeclaringType.FullName -eq 'EmojiModule.NativeEmojiBubble' -and $operand.Name -eq 'Show') { $bubbleShows++ }
                    if ($operand.DeclaringType.FullName -eq 'EmojiModule.EmojiStore' -and $operand.Name -in @('.ctor', 'Read', 'Cache', 'ReplaceCatalog', 'get_Items') -and $type.FullName -notlike '*SyncResourcesAsync*' -and $type.FullName -ne 'EmojiModule.EmojiStore') { throw "Disk/cache access outside startup worker: $($method.FullName) -> $operand" }
                }
                if (($operand -is [Mono.Cecil.FieldReference] -or $operand -is [Mono.Cecil.MethodReference]) -and $operand.Name -in @('_LastChatChannel', 'get__LastChatChannel') -and $type.FullName -like 'EmojiModule.NativeChatIntegration*' -and $method.Name -notin @('TryAppend', 'Reset', 'CaptureSendScope', 'CaptureDestination', 'IsSelectedPrivate', 'RefreshPrivates')) { throw "Native tab must not gate sending: $($method.FullName)" }
            }
        }
    }
    if ($bubbleShows -ne 1) { throw 'Emoji receive presentation must show exactly one native head bubble' }
    Write-Output 'PASS white picker background; native head-bubble call without official send APIs'
    if ($syncCalls -ne 1) { throw "Expected one startup worker call site; got $syncCalls" }
    $sprite = $runtime.Methods | Where-Object Name -eq 'GetSprite'
    $flags = @($sprite.Body.Instructions | Where-Object { $_.Operand -is [Mono.Cecil.MethodReference] -and $_.Operand.Name -eq 'set_hideFlags' })
    if ($flags.Count -lt 2) { throw 'Texture and sprite must survive unused-asset unloading' }
    Write-Output "PASS module $($assembly.Name.Version): one background startup sync; disk/cache operations confined to worker"
    Write-Output 'PASS per-open native page hook, text grid isolation, no refresh entry or native-tab send guard, persistent sprite/texture'
    Write-Output 'Metadata checks do not execute Unity; repeated open/close, tab switching and two-client delivery require in-game verification.'
}
finally { $assembly.Dispose() }
