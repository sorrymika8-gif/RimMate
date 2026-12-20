#requires -Version 7.6
# Run in a fresh .NET 10 PowerShell process. The only data is the in-memory
# test database. The real game loader and Harmony run without starting RimWorld.
param(
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld',
    [string]$HarmonyDll
)
$ErrorActionPreference = 'Stop'
$mod = Join-Path $PSScriptRoot '..\RimMate'
if (-not $HarmonyDll) {
    $steamApps = Split-Path -Parent (Split-Path -Parent $RimWorld)
    $HarmonyDll = Join-Path $steamApps 'workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll'
}
$gameDll = Join-Path $RimWorld 'Assembly-CSharp.dll'
$game = [Reflection.Assembly]::LoadFrom($gameDll)
$null = [Reflection.Assembly]::LoadFrom($HarmonyDll)
$patch = Get-Content -LiteralPath (Join-Path $mod 'Source\Core\XenotypeSaveCompatibility.cs') -Raw
$patchType = Add-Type -TypeDefinition $patch -ReferencedAssemblies @($gameDll, $HarmonyDll) -CompilerOptions '/nowarn:1701' -PassThru
$harmony = [HarmonyLib.Harmony]::new('rimmate.test.xenotype')
$harmony.PatchAll($patchType.Assembly)

$legacy = 'RimAgent_AI_Xenotype'
$current = 'RimMate_AI_Xenotype'
$xml = [xml](Get-Content -LiteralPath (Join-Path $mod 'Defs\AI_CharacterBase.xml') -Raw)
if ($xml.Defs.XenotypeDef.defName -cne $current) { throw 'Unexpected xenotype defName' }
$type = $game.GetType('RimWorld.XenotypeDef')
$db = $game.GetType('Verse.DefDatabase`1').MakeGenericType($type)
$defs = $db.GetField('defsByName', [Reflection.BindingFlags]'NonPublic, Static, Public').GetValue($null)
$loader = $game.GetType('Verse.ScribeExtractor').GetMethod('DefFromNode').MakeGenericMethod($type)
$oldNode = ([xml]"<xenotype>$legacy</xenotype>").DocumentElement
$newNode = ([xml]"<xenotype>$current</xenotype>").DocumentElement

if ([Verse.BackCompatibility]::BackCompatibleDefName($type, $legacy, $false, $oldNode) -cne $legacy) {
    throw 'Missing Biotech or absent new definition must not produce a dangling reference'
}
$ai = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($type)
$ai.defName = $current
$defs.Add($current, $ai)
foreach ($node in $oldNode, $newNode) {
    if (-not [object]::ReferenceEquals($loader.Invoke($null, @($node)), $ai)) { throw "Scribe failed to resolve $($node.InnerText)" }
}
if ($oldNode.InnerText -cne $legacy -or $newNode.InnerText -cne $current) { throw 'Input XML was modified' }
if ([Verse.BackCompatibility]::BackCompatibleDefName([Verse.ThingDef], $legacy, $false, $oldNode) -cne $legacy) {
    throw 'Unrelated Def type was remapped'
}
if ([Verse.BackCompatibility]::BackCompatibleDefName($type, $legacy, $true, $oldNode) -cne $legacy) {
    throw 'Def injection was remapped'
}
$other = [Runtime.CompilerServices.RuntimeHelpers]::GetUninitializedObject($type)
$other.defName = $legacy
$defs.Add($legacy, $other)
if (-not [object]::ReferenceEquals($loader.Invoke($null, @($oldNode)), $other)) { throw 'Existing legacy definition was shadowed' }
Write-Output '[PASS] Real Scribe and Harmony resolved both names and respected missing or competing definitions'
