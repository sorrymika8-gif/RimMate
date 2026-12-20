#requires -Version 7.4
# Preview by default. Close RimWorld before passing -Apply. The script only handles
# per-save data; desktop clients must be registered separately in RimMate settings.
[CmdletBinding()]
param(
    [string]$SaveData = (Join-Path $env:USERPROFILE 'AppData\LocalLow\Ludeon Studios\RimWorld by Ludeon Studios'),
    [switch]$RestoreKnownSlots,
    [switch]$RestoreAppearance,
    [switch]$Apply
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $SaveData).ProviderPath
if (-not (Test-Path -LiteralPath (Join-Path $root 'RimAgent\config.json') -PathType Leaf)) {
    throw "Missing RimAgent\config.json under $root"
}
if ($Apply -and (Get-Process -Name 'RimWorldWin64','RimWorld' -ErrorAction SilentlyContinue)) {
    throw 'Close RimWorld before applying the migration.'
}
if (-not ('RimMate.Core.LegacyDataMigration' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot '..\RimMate\Source\Core\LegacyDataMigration.cs')
}
$repairs = [System.Collections.Generic.Dictionary[string,string]]::new()
if ($RestoreKnownSlots) {
    $repairs.Add('antigravity/antigravity-1/agent-1', 'default')
    $repairs.Add('dsh/dsh-2/deepseek-2', 'deepseek')
    $repairs.Add('codex/codex-3/gpt-3', 'gpt')
}
if (-not $Apply) { Write-Output 'Preview only. Pass -Apply to write files.' }
$report = [RimMate.Core.LegacyDataMigration]::Run($root, $Apply.IsPresent, $true, $RestoreAppearance.IsPresent, $repairs)
if ($report.Length -eq 0) { Write-Output 'Already up to date.' }
else { $report }
