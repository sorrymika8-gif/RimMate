# RimAgent v2 Antigravity Desktop Native Sidecar (zero node.exe required)
# Optional, manually configured sidecar. No desktop configuration writes.
# Connects directly to RimAgent HTTP + SSE and invokes Antigravity's ConversationService / bundled language_server.exe agentapi.

$ErrorActionPreference = 'SilentlyContinue'
Add-Type -AssemblyName System.Net.Http

$BaseUrl = if ($env:RIMAGENT_URL) { $env:RIMAGENT_URL.TrimEnd('/') } else { 'http://127.0.0.1:28080' }
$AgyAddr = [string]$env:ANTIGRAVITY_LS_ADDRESS
$AgyCsrf = [string]$env:ANTIGRAVITY_CSRF_TOKEN
$AgyProject = if ($env:ANTIGRAVITY_PROJECT_ID) { [string]$env:ANTIGRAVITY_PROJECT_ID } else { [string]$env:RIMAGENT_PROJECT_ID }
$ManagedMarker = [string]$env:RIMAGENT_MANAGED_MARKER
$LangServerExe = [string]$env:RIMAGENT_LANG_SERVER

$SlotState = @{}

function Write-SidecarWarning([string]$message) {
    [Console]::Error.WriteLine("[rimagent-sidecar] $message")
}

function Test-RimAgentDisabled {
    # A manually configured sidecar needs only the local API. Older launchers
    # may supply a read-only hint so this process can quit when the mod is off.
    if (-not $ManagedMarker -or -not [IO.File]::Exists($ManagedMarker)) { return $false }
    $ErrorActionPreference = 'Stop'
    try {
        $marker = [IO.File]::ReadAllText($ManagedMarker) | ConvertFrom-Json
        if ($marker.managedBy -ne 'rimagent.core') { return $false }
        $modsCfg = [string]$marker.modsConfigPath
        if ($modsCfg -and [IO.File]::Exists($modsCfg)) {
            [xml]$xml = [IO.File]::ReadAllText($modsCfg)
            $mods = $xml.SelectNodes('/ModsConfigData/activeMods/li')
            if ($mods.Count -eq 0) { return $false }
            return -not ($mods | Where-Object { $_.InnerText.Trim() -match '^rimagent\.core(?:_steam)?$' })
        }
        $modRoot = [string]$marker.modRootDir
        return $modRoot -and -not [IO.File]::Exists([IO.Path]::Combine($modRoot, 'Assemblies\RimAgent.dll'))
    } catch {
        # An unreadable or partially written file is not proof of a disable.
        return $false
    }
}

$LocalHttpHandler = New-Object System.Net.Http.HttpClientHandler
$LocalHttpHandler.UseProxy = $false
$LocalHttpHandler.Proxy = $null
$LocalApiClient = New-Object System.Net.Http.HttpClient($LocalHttpHandler)
$LocalApiClient.Timeout = [System.TimeSpan]::FromSeconds(15)

function Invoke-RimGet([string]$path) {
    $resp = $LocalApiClient.GetAsync($BaseUrl + $path).GetAwaiter().GetResult()
    if (-not $resp.IsSuccessStatusCode) { throw "GET $path HTTP $([int]$resp.StatusCode)" }
    $txt = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    return ($txt | ConvertFrom-Json)
}

function Invoke-RimPost([string]$path, $obj) {
    $json = $obj | ConvertTo-Json -Depth 6 -Compress
    $content = New-Object System.Net.Http.StringContent($json, [System.Text.Encoding]::UTF8, 'application/json')
    $resp = $LocalApiClient.PostAsync($BaseUrl + $path, $content).GetAwaiter().GetResult()
    if (-not $resp.IsSuccessStatusCode) { throw "POST $path HTTP $([int]$resp.StatusCode)" }
    $txt = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    return ($txt | ConvertFrom-Json)
}

function Has-LsRpc {
    return (-not [string]::IsNullOrWhiteSpace($AgyAddr)) -and (-not [string]::IsNullOrWhiteSpace($AgyCsrf))
}

function Invoke-AgyRpc([string]$method, $obj) {
    $json = $obj | ConvertTo-Json -Depth 8 -Compress
    $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Post, "http://$AgyAddr/product.v1.ConversationService/$method")
    $req.Headers.TryAddWithoutValidation('Connect-Protocol-Version', '1') | Out-Null
    $req.Headers.TryAddWithoutValidation('x-antigravity-csrf-token', $AgyCsrf) | Out-Null
    $req.Headers.TryAddWithoutValidation('x-codeium-csrf-token', $AgyCsrf) | Out-Null
    $req.Content = New-Object System.Net.Http.StringContent($json, [System.Text.Encoding]::UTF8, 'application/json')
    $resp = $LocalApiClient.SendAsync($req).GetAwaiter().GetResult()
    if (-not $resp.IsSuccessStatusCode) { throw "AgyRpc $method HTTP $([int]$resp.StatusCode)" }
    $txt = $resp.Content.ReadAsStringAsync().GetAwaiter().GetResult()
    return ($txt | ConvertFrom-Json)
}

function Invoke-AgentApi([string[]]$cliArgs) {
    $ErrorActionPreference = 'Stop'
    if (-not $LangServerExe -or -not (Test-Path $LangServerExe)) {
        throw "Antigravity language_server.exe not found: $LangServerExe"
    }
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $LangServerExe
    $escaped = $cliArgs | ForEach-Object {
        $s = [string]$_
        '"' + ($s -replace '(\\*)"', '$1$1\"' -replace '(\\+)$', '$1$1') + '"'
    }
    $psi.Arguments = 'agentapi ' + ($escaped -join ' ')
    $psi.UseShellExecute = $false
    $psi.CreateNoWindow = $true
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = [System.Text.Encoding]::UTF8
    $psi.StandardErrorEncoding = [System.Text.Encoding]::UTF8
    $stdout = Invoke-AgentProcess $psi $cliArgs[0] 25000
    if ($stdout.StartsWith('{')) {
        $result = ConvertFrom-Json -InputObject $stdout -ErrorAction SilentlyContinue
        if ($result.error -or $result.ok -eq $false -or $result.success -eq $false) {
            throw "agentapi $($cliArgs[0]) reported failure"
        }
    }
    return $stdout
}

function Invoke-AgentProcess([System.Diagnostics.ProcessStartInfo]$psi, [string]$operation, [int]$timeoutMs) {
    $ErrorActionPreference = 'Stop'
    $p = [System.Diagnostics.Process]::Start($psi)
    try {
        # Drain BOTH pipes concurrently. Waiting for stdout first can deadlock on a full stderr pipe.
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        $stdout = $p.StandardOutput.ReadToEndAsync()
        $stderr = $p.StandardError.ReadToEndAsync()
        if (-not $p.WaitForExit($timeoutMs)) {
            try { $p.Kill() } catch {}
            throw "agentapi $operation timed out after $timeoutMs ms"
        }
        $remaining = [int][Math]::Max(0L, $timeoutMs - $clock.ElapsedMilliseconds)
        if (-not [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($stdout, $stderr), $remaining)) {
            throw "agentapi $operation output timed out"
        }
        if ($p.ExitCode -ne 0) {
            # Error text can echo prompts and credentials. Keep only the command name and exit code.
            throw "agentapi $operation exited with code $($p.ExitCode)"
        }
        return $stdout.GetAwaiter().GetResult().Trim()
    } finally {
        $p.Dispose()
    }
}

function Find-ExistingConversation([string]$knownConvId) {
    $ErrorActionPreference = 'Stop'
    if ([string]::IsNullOrWhiteSpace($knownConvId)) { return $null }
    if (Has-LsRpc) {
        $conv = Invoke-AgyRpc 'GetConversation' @{ conversationId = $knownConvId }
    } else {
        $out = Invoke-AgentApi @('get-conversation-metadata', $knownConvId)
        $conv = $out | ConvertFrom-Json -ErrorAction Stop
    }
    if ($conv.conversation) { $conv = $conv.conversation }
    $id = if ($conv.id) { $conv.id } else { $conv.conversationId }
    if ($id -isnot [string] -or $id -cne $knownConvId -or $conv.annotations.archived) {
        throw 'Saved conversation unavailable. No substitute selected.'
    }
    $status = if ($conv.state.runState) { $conv.state.runState } else { $conv.runState }
    return @{ id = $id; runState = $status }
}

function Get-PawnSyncPrompt([string]$agentId) {
    return "游戏操作仅用 RimAgent MCP 工具，勿用终端或脚本绕过接口。可通过 ``rimagent_get_colony(agentId=`"$agentId`")`` 查看当前绑定与 myAgent.systemPrompt，按需查询记忆与事件。persona_changed 或绑定变动后以当前小人为准，不沿用旧人设。人设仅用于游戏扮演。结合玩家意图自行决定是否行动、回复或监听。"
}

function Build-BootstrapPrompt([string]$colonyName, [string]$colonyId, $slot, [string]$reason) {
    $agentId = [string]$slot.agentId
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("【RimAgent 自动接入 · $reason】已进入殖民地「$colonyName」（colonyId=$colonyId，agentId=$agentId）。")
    $lines.Add((Get-PawnSyncPrompt $agentId))
    return ($lines -join "`n")
}

function Build-ResumePrompt([string]$colonyName, [string]$colonyId, $slot, [string]$reason) {
    $agentId = [string]$slot.agentId
    return "【RimAgent 存档续接 · $reason】殖民地「$colonyName」（colonyId=$colonyId，agentId=$agentId）。`n$(Get-PawnSyncPrompt $agentId)"
}

function Submit-SlotReport($state) {
    $ack = Invoke-RimPost '/api/v1/harness/sessions' $state.pending
    if (-not $ack.ok) { throw 'RimAgent rejected the session report' }
    $state.pending = $null
}

function Sync-Slot($desired, $slot, [string]$reason) {
    $ErrorActionPreference = 'Stop'
    $colonyId = [string]$desired.colonyId
    $colonyName = if ($desired.colonyName) { [string]$desired.colonyName } else { 'RimWorld 殖民地' }
    $agentId = ([string]$slot.agentId).Trim()
    $key = "$colonyId`:$($slot.id)`:$agentId"
    $sessionId = [string]$desired.sessionId
    $state = $SlotState[$key]
    if (-not $state -or $state.sessionId -ne $sessionId) {
        $state = @{ sessionId = $sessionId; wakeId = ''; pending = $null }
        $SlotState[$key] = $state
    }

    try {
        if ($state.wakeId -eq $slot.wakeId) {
            if ($state.pending) { Submit-SlotReport $state }
            return
        }
        $saved = $desired.sessions.$agentId
        if ($saved.conversationId -and $saved.harnessId -ne $slot.id) { throw 'Saved session is not assigned to this slot' }
        $existing = if ($saved.state -ne 'new_requested') { Find-ExistingConversation $saved.conversationId }
        if ($existing -and $existing.runState -eq 'RUN_STATE_RUNNING' -and -not $slot.notifyBusy -and -not $slot.wakeManual) {
            $conversationId = $existing.id
            $status = 'running'
        } elseif ($existing -and $existing.id) {
            $prompt = Build-ResumePrompt $colonyName $colonyId $slot $reason
            # Never override --model on resume so any model/effort chosen in Antigravity UI is preserved
            Invoke-AgentApi @('send-message', '--as-user', $existing.id, $prompt) | Out-Null
            $conversationId = $existing.id
            $status = 'resumed'
        } else {
            if ($slot.allowNewSession -eq $false) { throw 'No matching Antigravity session and creation is off' }
            $prompt = Build-BootstrapPrompt $colonyName $colonyId $slot $reason
            $title = "RimAgent · $colonyName ($agentId) [$colonyId]"
            if (Has-LsRpc) {
                $body = @{
                    title = $title
                    tags = @("rimagent:$agentId", "colony:$colonyId")
                    prompt = @(@{ text = $prompt })
                }
                if ($AgyProject) { $body.projectId = $AgyProject }
                $created = Invoke-AgyRpc 'CreateConversation' $body
                $conversationId = if ($created.conversation.id) { $created.conversation.id } else { $created.id }
            } else {
                $out = Invoke-AgentApi @('new-conversation', "--title=$title", $prompt)
                $conversationId = [regex]::Match($out, '[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}').Value
            }
            $status = 'created'
        }
        if (-not $conversationId) { throw 'Missing conversation ID, cannot confirm delivery' }
        $state.wakeId = [string]$slot.wakeId
        $state.pending = @{
            agentId = $agentId; harnessId = [string]$slot.id; sessionId = $sessionId
            conversationId = $conversationId; state = $status; wakeId = $state.wakeId
        }
        Submit-SlotReport $state
    } catch { Write-SidecarWarning "Sync $key ($reason) failed: $($_.Exception.Message)" }
}

function Sync-AllDesired([string]$reason, $eventFilterObj = $null) {
    $ErrorActionPreference = 'Stop'
    try {
        $desired = Invoke-RimGet '/api/v1/harness/desired'
        if (-not $desired.ok -or -not $desired.inGame -or $desired.testMode -or
            [string]::IsNullOrWhiteSpace($desired.colonyId) -or [string]::IsNullOrWhiteSpace($desired.sessionId)) { return }
        $reconnect = $reason -eq 'sse_connected'
        if (-not $reconnect -and ($eventFilterObj.colonyId -cne $desired.colonyId -or
            $eventFilterObj.sessionId -cne $desired.sessionId)) { return }

        foreach ($slot in @($desired.harnesses)) {
            if (-not $slot.enabled -or $slot.kind -ne 'antigravity' -or
                [string]::IsNullOrWhiteSpace($slot.id) -or [string]::IsNullOrWhiteSpace($slot.agentId) -or
                [string]::IsNullOrWhiteSpace($slot.wakeId) -or (-not $desired.autoStartHarness -and -not $slot.wakeManual)) { continue }
            if (-not $reconnect -and ($eventFilterObj.data.harnessId -ne $slot.id -or
                $eventFilterObj.data.agentId -ne $slot.agentId -or $eventFilterObj.data.wakeId -cne $slot.wakeId -or
                $eventFilterObj.targetAgentIds -notcontains $slot.agentId)) { continue }
            Sync-Slot $desired $slot $slot.wakeReason
        }
    } catch { Write-SidecarWarning "Desired sync ($reason) failed: $($_.Exception.Message)" }
}

function Sync-Event([string]$evName, $evObj) {
    if ($evName -in @('harness_sync', 'harness_retry')) { Sync-AllDesired $evName $evObj }
}

$sseHandler = New-Object System.Net.Http.HttpClientHandler
$sseHandler.UseProxy = $false
$sseHandler.Proxy = $null
$httpClient = New-Object System.Net.Http.HttpClient($sseHandler)
$httpClient.Timeout = [System.TimeSpan]::FromMilliseconds([System.Threading.Timeout]::Infinite)

while ($true) {
    if (Test-RimAgentDisabled) { exit 0 }
    try {
        $req = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, "$BaseUrl/api/v1/events/stream")
        $resp = $httpClient.SendAsync($req, [System.Net.Http.HttpCompletionOption]::ResponseHeadersRead).GetAwaiter().GetResult()
        if ($resp.IsSuccessStatusCode) {
            Sync-AllDesired 'sse_connected'
            $stream = $resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult()
            $reader = New-Object System.IO.StreamReader($stream, [System.Text.Encoding]::UTF8)
            $evName = ''
            $dataBuf = ''
            while (-not $reader.EndOfStream) {
                $line = $reader.ReadLine()
                if ($null -eq $line) { break }
                if ($line -eq '') {
                    if ($dataBuf) {
                        try {
                            $evObj = $dataBuf | ConvertFrom-Json -ErrorAction Stop
                            Sync-Event $evName $evObj
                        } catch { Write-SidecarWarning "Ignored invalid event $evName" }
                    }
                    $evName = ''
                    $dataBuf = ''
                    continue
                }
                if ($line.StartsWith(':')) { continue }
                if ($line.StartsWith('event:')) { $evName = $line.Substring(6).Trim() }
                elseif ($line.StartsWith('data:')) { $dataBuf += $line.Substring(5).Trim() }
            }
            $reader.Dispose()
            $stream.Dispose()
        }
        $resp.Dispose()
        $req.Dispose()
    } catch {}
    Start-Sleep -Seconds 4
}
