#requires -Version 7.4
# Test already installed, verified files. Never rebuild or install into the selected game.
param(
    [Parameter(Mandatory)][string]$Candidate,
    [Parameter(Mandatory)][string]$RimWorld,
    [ValidateSet('core','gemini','ds','gpt','geDs','geGpt','dsGpt','all')]
    [string[]]$Cases = @('dsGpt','all','core','gpt','ds','gemini','geGpt','geDs'),
    [ValidateSet('On','Off')][string[]]$Biotech = @('On','Off'),
    [string]$OutputDirectory = (Join-Path $env:TEMP ('RimAgent-results-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))),
    [int]$Port = 28081,
    [switch]$CoreOnly
)
$ErrorActionPreference = 'Stop'
$RimWorld = (Resolve-Path -LiteralPath $RimWorld).ProviderPath
if (!(Test-Path -LiteralPath (Join-Path $RimWorld 'RimWorld.exe') -PathType Leaf)) { throw 'Missing RimWorld.exe' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Use an empty, new output path.' }
$verify = Join-Path $PSScriptRoot 'verify-workshop.ps1'
$verifyArgs = @{ Candidate = $Candidate; ModsDirectory = (Join-Path $RimWorld 'Mods') }
if ($CoreOnly) {
    # Core smoke tests need neither HAR nor any installed character package.
    $verifyArgs.CoreOnly = $true
    $Cases = @('core')
    if (!$PSBoundParameters.ContainsKey('Biotech')) { $Biotech = @('Off', 'On') }
} else {
    $verifyArgs.Package = @('RimAgent','GeminiGirl','DSWhaleGirl','GPTDragonGirl')
}
& $verify @verifyArgs
$matrix = @{
    core = @()
    gemini = @('-WithGeminiGirl')
    ds = @('-WithDSWhaleGirl')
    gpt = @('-WithGPTDragonGirl')
    geDs = @('-WithGeminiGirl','-WithDSWhaleGirl')
    geGpt = @('-WithGeminiGirl','-WithGPTDragonGirl')
    dsGpt = @('-WithDSWhaleGirl','-WithGPTDragonGirl')
    all = @('-WithDSWhaleGirl','-WithGPTDragonGirl','-WithGeminiGirl')
}
$playerLog = Join-Path $env:USERPROFILE 'AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios\Logs\Player.log'
$null = New-Item -ItemType Directory -Path $OutputDirectory
$results = @()
foreach ($set in ($Cases | Select-Object -Unique)) {
    foreach ($mode in ($Biotech | Select-Object -Unique)) {
        if (Get-Process -Name RimWorld -ErrorAction SilentlyContinue) { throw 'RimWorld already running. No other instance will be started.' }
        $flags = @($matrix[$set])
        $flags += if ($mode -eq 'On') { '-WithBiotech' } else { '-WithoutBiotech' }
        $name = "$set-Biotech$mode"
        $log = Join-Path $OutputDirectory "$name.log"
        Write-Host "[RUN] $name"
        $started = Get-Date
        & (Join-Path $PSHOME 'pwsh.exe') -NoProfile -File (Join-Path $PSScriptRoot 'ci-e2e.ps1') -RimWorld $RimWorld -Port $Port -SkipBuild -TestReload -TestBills @flags *> $log
        $exitCode = $LASTEXITCODE
        $raw = Get-Content -LiteralPath $log -Raw
        $summary = [regex]::Match($raw,'Summary: (\d+) passed, (\d+) failed')
        $engine = [regex]::Match($raw,'Player.log errors: (\d+)')
        $warn = [regex]::Match($raw,'Player.log warnings: (\d+)')
        $success = ($exitCode -eq 0 -and $summary.Success -and $summary.Groups[2].Value -eq '0' -and
            $engine.Success -and $engine.Groups[1].Value -eq '0' -and $raw.Contains('ALL E2E TESTS PASSED'))
        if ($engine.Success -and (Get-Item -LiteralPath $playerLog).LastWriteTime -ge $started) {
            Copy-Item -LiteralPath $playerLog -Destination (Join-Path $OutputDirectory "$name-player.log")
        }
        $results += [pscustomobject]@{
            case=$set; biotech=$mode; ok=$success; passed=$summary.Groups[1].Value
            failed=$summary.Groups[2].Value; errors=$engine.Groups[1].Value; warnings=$warn.Groups[1].Value
        }
        $results | Export-Csv -LiteralPath (Join-Path $OutputDirectory 'results.csv') -NoTypeInformation -Encoding utf8
        Write-Host "$name $($summary.Value) $($engine.Value) $($warn.Value)"
        if (!$success) { Write-Warning "Review $log" }
    }
}
& $verify @verifyArgs
Write-Host "Results in $OutputDirectory"
if ($results.Where({ !$_.ok }).Count) { throw 'One or more cases failed.' }

