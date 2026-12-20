# Autonomous End-to-End CI/CD runner for RimAgent against live RimWorld 1.7 (-quicktest)
# Uses a persistent isolated -savedatafolder (keeps ShaderCache/TextureCache warm for fast ~15s boot,
# never touches player saves or ModsConfig.xml).
param(
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld',
    [int]$Port = 28081,
    [switch]$SkipBuild,
    [switch]$TestReload,
    [switch]$TestPersona,
    [switch]$WithAppearanceFixes,
    [switch]$TestBills,
    [switch]$WithBiotech,
    [switch]$WithoutBiotech,
    [switch]$WithGeminiGirl,
    [switch]$WithDSWhaleGirl,
    [switch]$WithGPTDragonGirl
)

$ErrorActionPreference = 'Stop'
if ($WithBiotech -and $WithoutBiotech) { throw 'Choose only one Biotech mode.' }
$here = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
if ($TestPersona) {
    if (!$PSBoundParameters.ContainsKey('RimWorld') -or
        [IO.Path]::GetFullPath($RimWorld).TrimEnd('\') -eq 'D:\SteamLibrary\steamapps\common\RimWorld') {
        throw 'Use -RimWorld with a disposable copy for the UI probe.'
    }
    $WithGPTDragonGirl = $true
    $TestReload = $true
}

$running = Get-Process -Name RimWorld -ErrorAction SilentlyContinue
if ($running) {
    Write-Error "RimWorld is already running (pid=$($running.Id)). Close it before running CI E2E."
    exit 1
}

if (-not $SkipBuild) {
    Write-Host '[CI] Building and installing selected mods...'
    $buildList = @('RimAgent')
    if ($WithGeminiGirl) { $buildList += 'GeminiGirl' }
    if ($WithDSWhaleGirl) { $buildList += 'DSWhaleGirl' }
    if ($WithGPTDragonGirl) { $buildList += 'GPTDragonGirl' }
    & (Join-Path $here 'build.ps1') -Only $buildList -RimWorld $RimWorld
}

$sandboxRoot = Join-Path $env:TEMP 'rimagent-ci-sandbox'
$cfgDir = Join-Path $sandboxRoot 'Config'
$rimAgentDir = Join-Path $sandboxRoot 'RimAgent'
New-Item -ItemType Directory -Force -Path $cfgDir | Out-Null
# Clean previous RimAgent state/memory/logs while keeping TextureCache/ShaderCache warm
if (Test-Path -LiteralPath $rimAgentDir) {
    $target = (Resolve-Path -LiteralPath $rimAgentDir).ProviderPath
    if ($target -ne [IO.Path]::GetFullPath((Join-Path $env:TEMP 'rimagent-ci-sandbox\RimAgent')) -or
        (Get-Item -LiteralPath $sandboxRoot).LinkType -or (Get-Item -LiteralPath $rimAgentDir).LinkType) {
        throw "Refusing to clear sandbox link or unexpected path: $target"
    }
    Remove-Item -LiteralPath $target -Recurse -Force
}

# Exercise all three slots without launching desktop clients. TestMode makes sync a dry run.
New-Item -ItemType Directory -Path $rimAgentDir -Force | Out-Null
$slots = @(
    @{ id = 'antigravity-main'; kind = 'antigravity'; agentId = 'default'; enabled = $true },
    @{ id = 'dsh-main'; kind = 'dsh'; agentId = 'deepseek'; enabled = $true },
    @{ id = 'codex-main'; kind = 'codex'; agentId = 'gpt'; enabled = $true }
)
$fixtureConfig = @{ harnesses = $slots }
if ($WithAppearanceFixes) {
    $fixtureConfig.restoreLegacyClothTint = $true
    $fixtureConfig.forceWhiteCharacterTint = $true
}
# Simulate a legacy config and untrusted copies left by an earlier release.
if ($TestPersona) {
    $fixtureConfig.replaceRandomPersona = $false
    $fixtureConfig.soloCharacterUsesDefault = $true
    $fixtureConfig.activeSystemPrompts = @{ gpt = 'ci-retired-preset' }
    $preserved = @{}
    foreach ($name in 'system_prompts.json','system_prompt_gpt.md') {
        $file = Join-Path $rimAgentDir $name
        Set-Content -LiteralPath $file -Encoding UTF8 -Value '{"gpt":"ci-retired-preset"}'
        $preserved[$file] = (Get-FileHash -LiteralPath $file).Hash
    }
}
$fixtureConfig | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $rimAgentDir 'config.json') -Encoding UTF8

$extraDeps = ''
$extraCharMods = ''
$enableBiotech = $WithBiotech -or (-not $WithoutBiotech -and ($WithGeminiGirl -or $WithDSWhaleGirl -or $WithGPTDragonGirl))
if ($enableBiotech) { $extraDeps += "`r`n    <li>ludeon.rimworld.biotech</li>" }
if ($WithGeminiGirl -or $WithDSWhaleGirl -or $WithGPTDragonGirl) {
    $extraDeps += "`r`n    <li>erdelf.humanoidalienraces</li>"
    if ($WithGeminiGirl) { $extraCharMods += "`r`n    <li>rimagent.geminigirl</li>" }
    if ($WithDSWhaleGirl) { $extraCharMods += "`r`n    <li>ds.whale.girl</li>" }
    if ($WithGPTDragonGirl) { $extraCharMods += "`r`n    <li>rimagent.gptdragongirl</li>" }
}

$modsXml = @"
<?xml version="1.0" encoding="utf-8"?>
<ModsConfigData>
  <version>1.7.4985 rev1208</version>
  <activeMods>
    <li>brrainz.harmony</li>
    <li>ludeon.rimworld</li>
    <li>cj.rimtalk</li>$extraDeps
    <li>rimagent.core</li>$extraCharMods
  </activeMods>
  <knownExpansions>
    <li>ludeon.rimworld.biotech</li>
  </knownExpansions>
</ModsConfigData>
"@
Set-Content -Path (Join-Path $cfgDir 'ModsConfig.xml') -Value $modsXml -Encoding UTF8

$prefsXml = @'
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <runInBackground>True</runInBackground>
  <pauseOnLoad>False</pauseOnLoad>
  <devMode>True</devMode>
  <fullscreen>False</fullscreen>
  <screenWidth>1024</screenWidth>
  <screenHeight>768</screenHeight>
</PrefsData>
'@
Set-Content -Path (Join-Path $cfgDir 'Prefs.xml') -Value $prefsXml -Encoding UTF8

$exe = Join-Path $RimWorld 'RimWorld.exe'
$args = @(
    '-quicktest',
    ('"-savedatafolder=' + $sandboxRoot + '"'),
    '-rimagent-test',
    "-rimagent-port=$Port"
)

if ($TestReload) { $args += '-rimagent-test-reload' }
if ($TestPersona) {
    $args += '-rimagent-persona-probe'
    $assemblyDir = Join-Path $RimWorld 'Mods\RimAgent\Assemblies'
    $probe = Join-Path $assemblyDir 'RimAgent.PersonaProbe.dll'
    if (Test-Path -LiteralPath $probe) { throw "Probe already present: $probe" }
    $compiler = Get-ChildItem 'C:\Program Files\dotnet\sdk\*\Roslyn\bincore\csc.dll' |
        Sort-Object FullName -Descending | Select-Object -First 1
    $probeRsp = Join-Path $rimAgentDir 'persona.rsp'
    $refs = Get-Content -LiteralPath "$here\RimAgent\build.rsp" |
        Where-Object { $_ -like '-*' -and $_ -notlike '-out:*' }
    ($refs + @("-r:`"$assemblyDir\RimAgent.dll`"", "-out:`"$probe`"", "`"$here\tests\e2e\PersonaProbe.cs`"")) |
        Set-Content -LiteralPath $probeRsp -Encoding UTF8
    & dotnet $compiler.FullName "@$probeRsp"
    if ($LASTEXITCODE -ne 0) { throw 'Persona probe compile failed' }
}
Write-Host "[CI] Launching RimWorld -quicktest (port=$Port, sandbox=$sandboxRoot)..."

$testExit = 1
$proc = $null
try {
    $proc = Start-Process -FilePath $exe -ArgumentList $args -WorkingDirectory $RimWorld -WindowStyle Hidden -PassThru
    $env:RIMAGENT_PORT = "$Port"
    $env:RIMAGENT_DATA_DIR = $rimAgentDir
    $env:E2E_RELOAD = if ($TestReload) { '1' } else { '' }
    $env:E2E_PERSONA = if ($TestPersona) { '1' } else { '' }
    if ($TestBills) { $env:E2E_BILLS = '1' }
    $env:E2E_WITHOUT_BIOTECH = if ($enableBiotech) { '' } else { '1' }
    $env:E2E_WITH_GEMINI = if ($WithGeminiGirl) { '1' } else { '' }
    $env:E2E_WITH_DSW = if ($WithDSWhaleGirl) { '1' } else { '' }
    $env:E2E_WITH_GPT = if ($WithGPTDragonGirl) { '1' } else { '' }
    $env:E2E_BRIDGE = Join-Path $RimWorld 'Mods\RimAgent\Companion\RimAgentMcp.exe'
    & node (Join-Path $here 'tests\e2e\run.mjs')
    $testExit = $LASTEXITCODE
}
finally {
    Write-Host '[CI] Stopping RimWorld CI instance...'
    try {
        if ($proc -and -not $proc.HasExited) {
            Stop-Process -Id $proc.Id -Force -ErrorAction SilentlyContinue
            Start-Sleep -Milliseconds 1200
        }
    } catch {}
    if ($TestPersona) { Remove-Item -LiteralPath $probe -Force }
}

# Waylith can write Player.log in the default log folder even with -savedatafolder.
# Audit only the log belonging to this CI invocation.
$playerLog = Join-Path $env:USERPROFILE 'AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log'
if (Test-Path -LiteralPath $playerLog) {
    $raw = Get-Content -LiteralPath $playerLog -Raw -Encoding UTF8
    if ($raw.Contains("-rimagent-port=$Port") -and $raw.Contains($sandboxRoot)) {
        $engineErrors = [regex]::Matches($raw, '(?m)^\d{4}-\S+ \S+ +(?:ERROR|FATAL) [^\r\n]+')
        Write-Host "[CI] Player.log errors: $($engineErrors.Count)"
        $warnings = [regex]::Matches($raw, '(?m)^\d{4}-\S+ \S+ +WARN [^\r\n]+')
        Write-Host "[CI] Player.log warnings: $($warnings.Count)"
        $warnings | Where-Object { $_.Value -match 'rimagent|not deep-saved|Could not resolve reference|with null pawn' } |
            ForEach-Object { Write-Warning $_.Value }
        if ($engineErrors.Count) {
            $engineErrors | Select-Object -First 4 | ForEach-Object { Write-Host $_.Value }
            $testExit = 1
        }
    } else { Write-Warning 'Could not identify Player.log for this run'; $testExit = 1 }
} else { Write-Warning 'No Player.log available'; $testExit = 1 }

$agentLog = Join-Path $rimAgentDir 'rimagent.log'
Write-Host '[CI] Auditing rimagent.log...'
$logErrors = @()
if (Test-Path $agentLog) {
    $lines = Get-Content $agentLog -Encoding UTF8
    foreach ($l in $lines) {
        Write-Host "  $l"
        if ($l -match '\[ERROR\]') { $logErrors += $l }
    }
} else {
    Write-Warning "rimagent.log not found at $agentLog"
    $testExit = 1
}

if ($logErrors.Count -gt 0) {
    Write-Host '[CI] ERROR entries detected in rimagent.log!'
    $testExit = 1
}

$ggCheck = Join-Path $rimAgentDir 'geminigirl-check.txt'
if ($WithGeminiGirl) {
    if (Test-Path $ggCheck) {
        $ggTxt = Get-Content $ggCheck -Raw -Encoding UTF8
        Write-Host "[CI] GeminiGirl check: $($ggTxt.Trim())"
        if ($ggTxt -match 'False') {
            Write-Host '[CI] GeminiGirl Def check FAILED!'
            $testExit = 1
        }
    } else {
        Write-Host '[CI] GeminiGirl check file missing!'
        $testExit = 1
    }
}

$dswCheck = Join-Path $rimAgentDir 'dswhalegirl-check.txt'
if ($WithDSWhaleGirl) {
    if (Test-Path $dswCheck) {
        $dswTxt = Get-Content $dswCheck -Raw -Encoding UTF8
        Write-Host "[CI] DSWhaleGirl check: $($dswTxt.Trim())"
        if ($dswTxt -match 'False') {
            Write-Host '[CI] DSWhaleGirl Def check FAILED!'
            $testExit = 1
        }
    } else {
        Write-Host '[CI] DSWhaleGirl check file missing!'
        $testExit = 1
    }
}

$gptCheck = Join-Path $rimAgentDir 'gptdragongirl-check.txt'
if ($WithGPTDragonGirl) {
    if (Test-Path $gptCheck) {
        $gptTxt = Get-Content $gptCheck -Raw -Encoding UTF8
        Write-Host "[CI] GPTDragonGirl check: $($gptTxt.Trim())"
        if ($gptTxt -match 'False') {
            Write-Host '[CI] GPTDragonGirl Def check FAILED!'
            $testExit = 1
        }
    } else {
        Write-Host '[CI] GPTDragonGirl check file missing!'
        $testExit = 1
    }
}

if ($TestPersona) {
    $exports = @(Get-ChildItem -LiteralPath $rimAgentDir -File -Filter 'system_prompt*')
    $config = Get-Content -LiteralPath (Join-Path $rimAgentDir 'config.json') -Raw | ConvertFrom-Json -AsHashtable
    if ($exports.Count -ne $preserved.Count -or @($exports | Where-Object {
        (Get-FileHash -LiteralPath $_.FullName).Hash -ne $preserved[$_.FullName]
    }).Count -or @('activeSystemPrompts', 'replaceRandomPersona', 'soloCharacterUsesDefault' |
        Where-Object { $config.ContainsKey($_) }).Count) {
        Write-Host '[CI] Legacy persona files changed or obsolete configuration was persisted.'
        $testExit = 1
    } else {
        Write-Host '[CI] Retired settings gone, existing prompt files preserved, no new exports.'
    }
    foreach ($setting in 'restoreLegacyClothTint', 'forceWhiteCharacterTint') {
        if ($config[$setting] -ne $WithAppearanceFixes.IsPresent) {
            Write-Host "[CI] Appearance setting not preserved: $setting"
            $testExit = 1
        }
    }
}

if ($testExit -eq 0) {
    Write-Host '[CI] ALL E2E TESTS PASSED. No ERROR/FATAL entries. Review warnings separately.'
} else {
    Write-Host "[CI] E2E FAILED (exit=$testExit). Inspect sandbox: $sandboxRoot"
}
exit $testExit
