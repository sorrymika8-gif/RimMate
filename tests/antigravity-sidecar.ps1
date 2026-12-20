# Offline, no RimWorld, Antigravity, HTTP, user settings or test dependencies.
# powershell.exe -NoProfile -File tests\antigravity-sidecar.ps1
$ErrorActionPreference = 'Stop'
$path = Join-Path $PSScriptRoot '..\RimAgentMCP\auto-connect.ps1'
$errors = $null
$ast = [System.Management.Automation.Language.Parser]::ParseFile($path, [ref]$null, [ref]$errors)
if ($errors) { throw ($errors -join [Environment]::NewLine) }
if ([BitConverter]::ToString([IO.File]::ReadAllBytes($path), 0, 3) -ne 'EF-BB-BF') { throw 'Missing UTF-8 BOM' }
# Import only function definitions. Never start the sidecar or connect to a client.
foreach ($fn in $ast.EndBlock.Statements) {
    if ($fn -is [System.Management.Automation.Language.FunctionDefinitionAst]) {
        . ([scriptblock]::Create($fn.Extent.Text))
    }
}
$checks = 0
function Check([bool]$ok, [string]$name) {
    if (-not $ok) { throw "Failed: $name" }
    $script:checks++
}

Check ($ast.Extent.Text -notmatch '(?i)\b(?:Remove-Item|Set-Content|Add-Content|Copy-Item|Move-Item|New-Item)\b|::(?:Delete|Replace|WriteAll\w+|CreateDirectory|Copy|Move)\(') 'no desktop file mutations'
$legacySlot = @{ agentId = 'custom'; targetPawnHint = 'old-pawn'; characterDisplayName = 'old-name'; systemPrompt = 'old-persona' }
foreach ($prompt in @((Build-BootstrapPrompt 'home' 'c' $legacySlot 'load'), (Build-ResumePrompt 'home' 'c' $legacySlot 'chat'))) {
    Check ($prompt.Contains('rimagent_get_colony(agentId="custom")') -and $prompt.Contains('myAgent.systemPrompt') -and
        $prompt.Contains('persona_changed')) 'refresh the current pawn on entry and edit'
    Check ($prompt -notmatch 'old-(?:name|pawn|persona)') 'ignore legacy persona in the harness snapshot'
}
$ManagedMarker = ''
Check (-not (Test-RimAgentDisabled)) 'manual sidecar without a marker'
$fixture = Join-Path $PSScriptRoot ('sidecar-' + [Guid]::NewGuid().ToString('N'))
try {
    $plugin = Join-Path $fixture 'plugin[local]'
    $skill = Join-Path $fixture 'skill'
    [IO.Directory]::CreateDirectory($plugin) | Out-Null
    [IO.Directory]::CreateDirectory($skill) | Out-Null
    $ManagedMarker = Join-Path $plugin '.rimagent-managed'
    $files = @{
        managedBy = 'rimagent.core'
        modsConfigPath = Join-Path $fixture 'ModsConfig.xml'
        managedPluginDir = $plugin
        managedCodexConfigPath = Join-Path $fixture 'config.toml'
        managedCodexSkillDir = $skill
        managedDshPatchPath = Join-Path $fixture 'cordis.patch.yml'
    }
    [IO.File]::WriteAllText($ManagedMarker, ($files | ConvertTo-Json))
    [IO.File]::WriteAllText((Join-Path $plugin 'plugin.json'), 'fixture')
    [IO.File]::WriteAllText((Join-Path $plugin 'notes'), 'manual')
    [IO.File]::WriteAllText((Join-Path $skill 'notes'), 'manual')
    [IO.File]::WriteAllText((Join-Path $skill 'SKILL.md'), 'fixture')
    [IO.File]::WriteAllText((Join-Path $skill '.rimagent-managed'), 'managedBy=rimagent.core')
    [IO.File]::WriteAllText($files.managedDshPatchPath, '# rimagent-managed')
    $original = "setting = '''start`n`n`nend'''`n"
    $block = "# rimagent-managed-begin (auto-cleaned when RimAgent is disabled)`n[mcp_servers.rimagent]`nurl = 'fixture'`n# rimagent-managed-end`n"
    [IO.File]::WriteAllText($files.managedCodexConfigPath, $original + $block)
    [IO.File]::WriteAllText($files.modsConfigPath, '<ModsConfigData><activeMods>')
    Check (-not (Test-RimAgentDisabled)) 'partial XML ignored'
    foreach ($entry in @('rimagent.core', 'rimagent.core_steam', 'other')) {
        [IO.File]::WriteAllText($files.modsConfigPath, "<ModsConfigData><activeMods><li>$entry</li></activeMods></ModsConfigData>")
        Check ((Test-RimAgentDisabled) -eq ($entry -eq 'other')) "read-only disable check for $entry"
    }
    Check ([IO.File]::ReadAllText($files.managedCodexConfigPath) -ceq ($original + $block)) 'full TOML including legacy block preserved'
    Check ([IO.File]::ReadAllText($files.managedDshPatchPath) -ceq '# rimagent-managed') 'legacy YAML preserved'
    Check ([IO.File]::Exists((Join-Path $plugin 'notes')) -and [IO.File]::Exists((Join-Path $skill 'notes'))) 'custom files preserved'
    Check ([IO.File]::Exists((Join-Path $plugin 'plugin.json')) -and [IO.File]::Exists((Join-Path $skill 'SKILL.md'))) 'legacy plugin and skill preserved'
    Check ([IO.File]::Exists($ManagedMarker) -and [IO.File]::Exists((Join-Path $skill '.rimagent-managed'))) 'legacy markers preserved'
} finally {
    $target = (Resolve-Path -LiteralPath $fixture).Path
    if ([IO.Path]::GetDirectoryName($target) -eq $PSScriptRoot -and [IO.Path]::GetFileName($target) -match '^sidecar-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $target -Recurse -Force
    }
}

# Exercise the actual redirected-process code using only local, inert test children.
function New-TestChild([string]$code) {
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = Join-Path ([Environment]::SystemDirectory) 'cmd.exe'
    $psi.Arguments = '/d /q /c ' + $code
    $psi.RedirectStandardError = $true
    $psi.RedirectStandardOutput = $true
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    return $psi
}
$psi = New-TestChild 'echo ok & for /L %i in (1,1,3000) do @echo 012345678901234567890123456789 1>&2'
Check ((Invoke-AgentProcess $psi 'test' 8000) -eq 'ok') 'consume full stderr without deadlock'
$failure = ''
try { Invoke-AgentProcess (New-TestChild 'exit /b 7') 'test' 8000 } catch { $failure = $_.Exception.Message }
Check ($failure -like '*code 7') 'nonzero exit'
$failure = ''
$clock = [Diagnostics.Stopwatch]::StartNew()
try { Invoke-AgentProcess (New-TestChild 'for /L %i in (1,1,100000000) do @rem wait') 'test' 200 } catch { $failure = $_.Exception.Message }
Check ($failure -like '*timed out*' -and $clock.ElapsedMilliseconds -lt 4000) 'bounded timeout'

$LangServerExe = $PSCommandPath # Test-Path only. Process execution is now mocked.
$AgyAddr = ''
$AgyCsrf = ''
$SlotState = @{}
$desired = @{
    ok = $true; inGame = $true; autoStartHarness = $true; colonyId = 'c'; sessionId = 'first'
    harnesses = @(@{ id = 'slot'; agentId = 'default'; kind = 'antigravity'; enabled = $true; wakeId = 'first'; wakeReason = 'load' })
    sessions = @{ default = @{ harnessId = 'slot'; conversationId = 'existing' } }
}
$calls = @{ sends = 0; creates = 0; reports = 0; warnings = 0; status = 'idle' }
function Write-SidecarWarning($message) { $calls.warnings++ }
function Invoke-RimGet($path) { return $desired }
function Invoke-RimPost($path, $obj) {
    if ($path -ne '/api/v1/harness/sessions') { throw 'Unexpected path' }
    $calls.reports++
    if ($calls.reject) { return @{ok = $false} }
    $desired.sessions.default = $obj
    return @{ok = $true}
}
function Invoke-AgentProcess($psi, $operation, $timeoutMs) {
    switch ($operation) {
        'get-conversation-metadata' {
            if ($calls.status -eq 'unscoped') { return '{"runState":"RUN_STATE_IDLE"}' }
            if ($calls.status -eq 'mismatch') { return '{"id":"other"}' }
            if ($calls.status -eq 'text') { return 'ID existing-id-with-suffix' }
            if ($calls.status -eq 'unknown') { throw 'query failed' }
            if ($calls.status -eq 'running') { return '{"id":"existing","runState":"RUN_STATE_RUNNING"}' }
            return '{"id":"existing","runState":"RUN_STATE_IDLE"}'
        }
        'send-message' {
            $calls.sends++
            if ($calls.status -eq 'fail') { throw 'exit code 7' }
            if ($calls.status -eq 'error') { return '{"ok":false}' }
            return ''
        }
        'new-conversation' { $calls.creates++; return 'aeaa1d59-fd3f-4b22-8854-3bd911daafa1' }
        default { throw "Unexpected command $operation" }
    }
}
$slot = $desired.harnesses[0]
function New-TestWake {
    return @{ sessionId = $desired.sessionId; colonyId = 'c'; targetAgentIds = @('default')
              data = @{ harnessId = 'slot'; agentId = 'default'; wakeId = $slot.wakeId } }
}
$slot.enabled = $false
Sync-AllDesired 'sse_connected'
Sync-Event 'harness_sync' (New-TestWake)
Check ($calls.sends -eq 0 -and $calls.creates -eq 0 -and $calls.reports -eq 0) 'disabled slot never wakes'
$slot.enabled = $true
Sync-Event 'player_chat' (New-TestWake)
Sync-Event 'colony_loaded' (New-TestWake)
Sync-Event 'harness_sync' @{}
foreach ($field in 'sessionId', 'colonyId', 'targetAgentIds') {
    $eventData = New-TestWake
    $eventData[$field] = 'other'
    Sync-Event 'harness_sync' $eventData
    $eventData.Remove($field)
    Sync-Event 'harness_retry' $eventData
}
foreach ($field in 'agentId', 'harnessId', 'wakeId') {
    $eventData = New-TestWake
    $eventData.data[$field] = 'other'
    Sync-Event 'harness_retry' $eventData
    $eventData.data.Remove($field)
    Sync-Event 'harness_sync' $eventData
}
$slot.Remove('wakeId')
Sync-AllDesired 'sse_connected'
Sync-Event 'harness_sync' (New-TestWake)
$slot.wakeId = 'first'
$desired.sessions.default.Remove('harnessId')
Sync-AllDesired 'sse_connected'
$desired.sessions.default.harnessId = 'slot'
Check ($calls.sends -eq 0 -and $calls.reports -eq 0 -and $calls.creates -eq 0) 'ignore unscoped and stale events or sessions'
Sync-Event 'harness_sync' (New-TestWake)
Check ($calls.sends -eq 1 -and $desired.sessions.default.wakeId -eq 'first' -and $desired.sessions.default.state -eq 'resumed') 'scoped wake'
Sync-AllDesired 'sse_connected'
Sync-Event 'harness_retry' (New-TestWake)
$SlotState.Clear()
$slot.wakeId = ''
Sync-AllDesired 'sse_connected'
Check ($calls.sends -eq 1 -and $calls.reports -eq 1) 'no duplicate after reconnect, retry or restart'
$desired.sessionId = 'second'
$slot.wakeId = 'second'
Sync-AllDesired 'sse_connected'
$desired.sessionId = 'third'
$slot.wakeId = 'third'
Sync-Event 'harness_retry' (New-TestWake)
Check ($calls.sends -eq 3 -and $desired.sessions.default.sessionId -eq 'third') 'reload and reconnect'
$desired.autoStartHarness = $false
$slot.wakeId = 'fourth'
Sync-AllDesired 'sse_connected'
Sync-Event 'harness_sync' (New-TestWake)
Check ($calls.sends -eq 3) 'auto start disabled'
$slot.wakeManual = $true
Sync-Event 'harness_sync' (New-TestWake)
Check ($calls.sends -eq 4) 'manual sync remains available'
$slot.wakeId = 'fifth'
Sync-AllDesired 'sse_connected'
Check ($calls.sends -eq 5) 'pending manual wake on reconnect'
$desired.autoStartHarness = $true
$slot.wakeManual = $false
$slot.wakeId = 'sixth'
$calls.status = 'running'
Sync-Event 'harness_retry' (New-TestWake)
Check ($calls.sends -eq 5 -and $desired.sessions.default.state -eq 'running') 'running only reported'
$slot.wakeId = 'seventh'
foreach ($invalid in 'unknown','mismatch','unscoped','text') {
    $calls.status = $invalid
    Sync-Event 'harness_sync' (New-TestWake)
    Check ($calls.creates -eq 0 -and $calls.sends -eq 5 -and $calls.reports -eq 6) "reject invalid conversation $invalid"
}
$calls.status = 'fail'
Sync-Event 'harness_retry' (New-TestWake)
$calls.status = 'error'
Sync-Event 'harness_retry' (New-TestWake)
Check ($calls.reports -eq 6 -and $calls.sends -eq 7 -and $calls.warnings -gt 0) 'failed CLI and JSON error never reported as success'
$calls.status = 'idle'
$calls.reject = $true
Sync-Event 'harness_retry' (New-TestWake)
$calls.reject = $false
Sync-AllDesired 'sse_connected'
Check ($calls.sends -eq 8 -and $calls.reports -eq 8 -and $desired.sessions.default.wakeId -eq 'seventh') 'retry failed report without replay'
$desired.sessions.Clear()
$slot.wakeId = 'eighth'
Sync-Event 'harness_sync' (New-TestWake)
Sync-Event 'harness_retry' (New-TestWake)
Check ($calls.creates -eq 1 -and $desired.sessions.default.state -eq 'created' -and $desired.sessions.default.wakeId -eq 'eighth') 'ignore previously cached ID and create exactly once'
$AgyAddr = 'mock'
$AgyCsrf = 'mock'
$AgyProject = ''
function Invoke-AgyRpc($method, $obj) {
    if ($method -ne 'GetConversation' -or $obj.conversationId -ne 'existing') { throw 'Unexpected conversation search' }
    return @{conversation = @{ id = 'existing'; state = @{runState = 'RUN_STATE_IDLE'} }}
}
Check ($null -eq (Find-ExistingConversation '')) 'never search for unbound conversations'
Check ((Find-ExistingConversation 'existing').id -eq 'existing') 'verify the exact saved conversation'
Write-Output "PASS Antigravity sidecar ($checks checks, PowerShell $($PSVersionTable.PSVersion))"
