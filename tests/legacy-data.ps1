#requires -Version 7.4
# Exercise the same importer used at first boot and from the explicit merge CLI.
$ErrorActionPreference = 'Stop'
$root = [IO.Directory]::CreateTempSubdirectory('rimmate-legacy-').FullName
$old = Join-Path $root RimAgent
$new = Join-Path $root RimMate
$colony = '1234567890abcdef'
$memory = "memory\$colony"
$scriptPath = Join-Path $PSScriptRoot '..\scripts\migrate-rimagent.ps1'
function Assert-LegacyMigration([bool]$Condition, [string]$Failure) {
    if (-not $Condition) { throw $Failure }
}
try {
    [IO.Directory]::CreateDirectory("$old\$memory") | Out-Null
    @'
{
 "port":28089, "autoStartHarness":true, "autoBindCharacters":true, "memoryBranch":"",
 "restoreLegacyClothTint":true, "forceWhiteCharacterTint":true, "showAgentRoomBubbles":true,
 "pawnMultipliers":{"healthScale":7,"workSpeed":3},
 "harnesses":[{"id":"codex-3","kind":"codex","agentId":"gpt-3","enabled":true}],
 "colonies":{
  "1234567890abcdef":{"agents":[{"agentId":"gpt","pawnThingId":"old"},{"agentId":"d","pawnThingId":"other"}],
   "harnessSessions":{"gpt":{"conversationId":"archived"}},
   "personaRollOverrides":{"conflict":true,"missing":true}},
  "abcdef1234567890":{"agents":[],"harnessSessions":{"old":{"conversationId":"archived"}}}
 }
}
'@ | Set-Content -LiteralPath "$old\config.json"
    $hash = (Get-FileHash "$old\config.json").Hash
    Set-Content "$old\$memory\chat.jsonl" -Value '{"id":"a"}','{"id":"b","text":"old"}'
    Set-Content "$old\$memory\events.jsonl" -Value '{"id":"ev-1","sessionId":"1"}','{"id":"ev-1","tick":1}'
    Set-Content "$old\$memory\ignored.txt" -Value 'unrelated'
    Set-Content "$old\system_prompt_default.md" -Value 'unrelated'
    & $scriptPath -SaveData $root | Out-Null
    Assert-LegacyMigration (!(Test-Path $new)) 'Preview wrote files'
    [RimMate.Core.LegacyDataMigration]::Run($root, $true, $false, $false, $null) | Out-Null
    $initial = Get-Content "$new\config.json" -Raw | ConvertFrom-Json
    Assert-LegacyMigration ($initial.port -eq 28089 -and $initial.harnesses[0].agentId -eq 'gpt-3') 'Lost initial config'
    Assert-LegacyMigration (!(Select-String "$new\config.json" -Pattern 'archived|harnessSessions')) 'Imported old desktop sessions'
    Assert-LegacyMigration (!(Test-Path "$new\system_prompt_default.md") -and !(Test-Path "$new\$memory\ignored.txt")) 'Imported unrelated files'
    Assert-LegacyMigration ((Get-FileHash "$old\$memory\chat.jsonl").Hash -eq (Get-FileHash "$new\$memory\chat.jsonl").Hash) 'Lost initial memory'

    $initial.port = 28081
    $initial.forceWhiteCharacterTint = $initial.restoreLegacyClothTint = $initial.showAgentRoomBubbles = $false
    $initial.pawnMultipliers = @{healthScale=4}
    $initial.colonies = @{$colony=@{
        agents=@(@{agentId='gpt';pawnThingId='current'})
        harnessSessions=@{'gpt-3'=@{conversationId='old-slot'};gpt=@{conversationId='old-id'};d=@{conversationId='keep'}}
        personaRollOverrides=@{conflict=$false}
    }}
    $initial | ConvertTo-Json -Depth 10 | Set-Content "$new\config.json"
    $before = (Get-FileHash "$new\config.json").Hash
    Set-Content "$new\$memory\chat.jsonl" -Value '{"id":"b","text":"new"}','{"id":"c"}'
    Set-Content "$new\$memory\events.jsonl" -Value '{"id":"ev-1","sessionId":"2"}','{"id":"ev-1","tick":2}'
    $result = [RimMate.Core.LegacyDataMigration]::Run($root, $true, $false, $false, $null)
    Assert-LegacyMigration ($result.Length -eq 0) 'Automatic import repeated'
    & $scriptPath -SaveData $root -RestoreKnownSlots -RestoreAppearance | Out-Null
    Assert-LegacyMigration ((Get-FileHash "$new\config.json").Hash -eq $before) 'Preview changed existing config'
    $map = [System.Collections.Generic.Dictionary[string,string]]::new()
    $map.Add('codex/codex-3/gpt-3', 'gpt')
    [RimMate.Core.LegacyDataMigration]::Run($root, $true, $true, $true, $map) | Out-Null
    $merged = Get-Content "$new\config.json" -Raw | ConvertFrom-Json
    $data = $merged.colonies.$colony
    Assert-LegacyMigration ($merged.port -eq 28081 -and $merged.pawnMultipliers.healthScale -eq 4 -and $merged.pawnMultipliers.workSpeed -eq 3) 'Overwrote current settings'
    Assert-LegacyMigration ($merged.forceWhiteCharacterTint -and $merged.restoreLegacyClothTint -and $merged.showAgentRoomBubbles) 'Missing explicit UI restore'
    Assert-LegacyMigration ($merged.harnesses[0].agentId -eq 'gpt' -and $merged.harnesses[0].id -eq 'codex-3') 'Wrong slot mapping'
    Assert-LegacyMigration ($data.agents.Count -eq 2 -and $data.agents[0].pawnThingId -eq 'current') 'Wrong profile precedence'
    Assert-LegacyMigration ($data.harnessSessions.d.conversationId -eq 'keep' -and !$data.harnessSessions.gpt -and !$data.harnessSessions.'gpt-3') 'Wrong session invalidation'
    Assert-LegacyMigration ($data.personaRollOverrides.missing -and !$data.personaRollOverrides.conflict) 'Wrong persona precedence'
    Assert-LegacyMigration ($null -ne $merged.colonies.abcdef1234567890 -and !$merged.colonies.abcdef1234567890.harnessSessions) 'Wrong colony merge'
    $chat = Get-Content "$new\$memory\chat.jsonl" | ConvertFrom-Json
    Assert-LegacyMigration (($chat.id -join ',') -eq 'a,b,c' -and $chat[1].text -eq 'new') 'Wrong chat merge'
    Assert-LegacyMigration ((Get-Content "$new\$memory\events.jsonl").Count -eq 4) 'Events with repeated IDs were dropped'
    $backup = Get-ChildItem $new -Directory -Filter 'before-rimagent-*'
    Assert-LegacyMigration ((Get-FileHash "$($backup.FullName)\config.json").Hash -eq $before) 'No original backup'
    Assert-LegacyMigration ((Get-FileHash "$old\config.json").Hash -eq $hash) 'Source was changed'
    $result = [RimMate.Core.LegacyDataMigration]::Run($root, $true, $true, $true, $map)
    Assert-LegacyMigration ($result.Length -eq 0) 'Repeated explicit merge changed files'
    $unrelated = Join-Path $root 'unrelated'
    [IO.Directory]::CreateDirectory("$unrelated\RimAgent") | Out-Null
    Set-Content "$unrelated\RimAgent\config.json" -Value '{"port":28080,"colonies":{},"harnesses":[]}'
    $rejected = $false
    try { [RimMate.Core.LegacyDataMigration]::Run($unrelated, $true, $false, $false, $null) | Out-Null }
    catch { $rejected = $_.Exception.GetBaseException() -is [System.IO.InvalidDataException] }
    Assert-LegacyMigration ($rejected -and !(Test-Path "$unrelated\RimMate")) 'Unrelated mod accepted'
    Write-Output '[PASS] Legacy data import, merge, profile/slot conflicts, history, backups and repeat safety'
} finally {
    $dir = (Resolve-Path -LiteralPath $root).ProviderPath
    if ($dir -eq $root -and [IO.Path]::GetFileName($dir) -like 'rimmate-legacy-*' -and !(Get-Item -LiteralPath $dir).LinkType) {
        Remove-Item -LiteralPath $dir -Recurse -Force
    }
}
