#requires -Version 7.4
# Compile a standalone fixture into a fresh temporary directory. Never install or launch it here.
param(
    [Parameter(Mandatory)][string]$OutputRoot,
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld',
    [string]$RimAgentDll = (Join-Path $PSScriptRoot '..\..\..\RimAgent\Assemblies\RimAgent.dll'),
    [string]$HarmonyDll = 'D:\SteamLibrary\steamapps\workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll'
)
$ErrorActionPreference = 'Stop'
$output = [IO.Path]::GetFullPath($OutputRoot)
if ((Test-Path -LiteralPath $output) -or
    [IO.Path]::GetDirectoryName($output) -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath())) {
    throw 'Use a new output folder immediately under the temporary directory.'
}
$compiler = Get-ChildItem 'C:\Program Files\dotnet\sdk' -Directory |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$compiler) { throw 'Roslyn compiler unavailable' }
$mod = Join-Path $output 'ChatDebugFixture'
$assemblies = Join-Path $mod 'Assemblies'
New-Item -ItemType Directory -Path $assemblies, (Join-Path $mod 'About') -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'About.xml') -Destination (Join-Path $mod 'About')
$refs = @($RimAgentDll, $HarmonyDll)
foreach ($name in 'Assembly-CSharp','UnityStubs','System.Runtime','System.Collections','System.Private.CoreLib','System.IO.FileSystem','netstandard','mscorlib') {
    $refs += Join-Path $RimWorld ($name + '.dll')
}
$options = @('-nologo','-nostdlib+','-target:library','-langversion:latest','-optimize+','-codepage:65001',
    ('-out:' + (Join-Path $assemblies 'ChatDebugFixture.dll')))
$options += $refs | ForEach-Object { '-r:' + (Resolve-Path -LiteralPath $_).ProviderPath }
& dotnet $compiler @options (Join-Path $PSScriptRoot 'ChatDebugFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Fixture compilation failed' }
Write-Output $mod
