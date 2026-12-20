# Build RimMate for RimWorld 1.7 and optionally install it into the game's Mods folder.
# RimWorld 1.7 runs on .NET 10, so we compile against the game's own assemblies
# with the Roslyn shipped in the installed .NET SDK (no .NET 10 SDK needed).
param(
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld',
    [string]$HarmonyDll,
    [string]$RimTalkDll,
    [ValidateSet('RimMate', 'GeminiGirl', 'DSWhaleGirl', 'GPTDragonGirl', 'DemSisWeaponFix')]
    [string[]]$Only = @(),
    [string]$PackageRoot,
    [switch]$NoInstall
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path

$csc = Get-ChildItem 'C:\Program Files\dotnet\sdk' -Directory |
    Sort-Object Name -Descending |
    ForEach-Object { Join-Path $_.FullName 'Roslyn\bincore\csc.dll' } |
    Where-Object { Test-Path $_ } |
    Select-Object -First 1
if (-not $csc) { throw 'csc.dll not found in dotnet SDK' }

$steamApps = Split-Path -Parent (Split-Path -Parent $RimWorld)
$harmony = if ($HarmonyDll) { $HarmonyDll } else { Join-Path $steamApps 'workshop\content\294100\2009463077\1.7\Assemblies\0Harmony.dll' }
$rimtalk = if ($RimTalkDll) { $RimTalkDll } else { Join-Path $steamApps 'workshop\content\294100\3551203752\1.6\Assemblies\RimTalk.dll' }

$coreNames = @(
    'System.Runtime.dll', 'System.Private.CoreLib.dll', 'System.Collections.dll', 'System.Collections.Concurrent.dll',
    'System.Linq.dll', 'System.Runtime.Extensions.dll', 'System.Text.Encoding.dll', 'System.Text.Json.dll',
    'System.Text.Encodings.Web.dll', 'System.Text.RegularExpressions.dll', 'System.Buffers.dll',
    'System.Threading.dll', 'System.Threading.Thread.dll', 'netstandard.dll', 'mscorlib.dll', 'System.Memory.dll', 'System.Console.dll',
    'System.IO.FileSystem.dll', 'System.Runtime.InteropServices.dll', 'System.Net.Requests.dll', 'System.Net.Primitives.dll',
    'System.Net.Http.dll', 'System.Net.Sockets.dll', 'Microsoft.Win32.Primitives.dll', 'Microsoft.Win32.Registry.dll', 'System.Private.Uri.dll', 'System.Threading.Tasks.dll',
    'System.Diagnostics.Process.dll', 'System.ComponentModel.Primitives.dll',
    'System.Security.Cryptography.dll', 'System.Security.Cryptography.Algorithms.dll', 'System.Security.Cryptography.Primitives.dll'
)

function Build-Mod([string]$name) {
    $proj = Join-Path $here $name
    $src = Join-Path $proj 'Source'
    $sources = Get-ChildItem $src -Filter '*.cs' -Recurse -ErrorAction SilentlyContinue
    if (-not $sources) { Write-Host "[$name] no source, skipped"; return }

    $outdir = Join-Path $proj 'Assemblies'
    New-Item -ItemType Directory -Force -Path $outdir | Out-Null

    $refs = @(
        (Join-Path $RimWorld 'Assembly-CSharp.dll'),
        (Join-Path $RimWorld 'UnityStubs.dll')
    )
    if (Test-Path $harmony) { $refs += $harmony }
    if ($name -eq 'RimMate') {
        if (-not (Test-Path $rimtalk)) { throw "RimTalk.dll not found at $rimtalk" }
        $refs += $rimtalk
        $refs += Join-Path $RimWorld 'System.Xml.ReaderWriter.dll'
        $refs += Join-Path $RimWorld 'System.Private.Xml.dll'
    }
    if ($name -eq 'GeminiGirl' -or $name -eq 'DSWhaleGirl' -or $name -eq 'GPTDragonGirl') {
        $rimMateDll = Join-Path $here 'RimMate\Assemblies\RimMate.dll'
        if (-not (Test-Path $rimMateDll)) { throw "RimMate.dll not found at $rimMateDll (build RimMate first)" }
        $refs += $rimMateDll
    }
    foreach ($n in $coreNames) {
        $p = Join-Path $RimWorld $n
        if (Test-Path $p) { $refs += $p }
    }

    $lines = @(
        '-nologo', '-nostdlib+', '-target:library', '-langversion:latest', '-optimize+', '-codepage:65001',
        ('-out:"' + (Join-Path $outdir ($name + '.dll')) + '"')
    )
    foreach ($r in $refs) { $lines += ('-r:"' + $r + '"') }
    foreach ($s in $sources) { $lines += ('"' + $s.FullName + '"') }

    $rsp = Join-Path $proj 'build.rsp'
    Set-Content -Path $rsp -Value ($lines -join "`r`n") -Encoding UTF8

    & dotnet $csc "@$rsp"
    if ($LASTEXITCODE -ne 0) { throw "[$name] compile failed (exit $LASTEXITCODE)" }
    Write-Host "[$name] compiled -> $(Join-Path $outdir ($name + '.dll'))"

    if ($name -eq 'RimMate') {
        $compDir = Join-Path $proj 'Companion'
        $compSkillDir = Join-Path $compDir 'skills\rimworld-play'
        New-Item -ItemType Directory -Force -Path $compSkillDir | Out-Null
        Copy-Item (Join-Path $here 'RimMateMCP\server.js') (Join-Path $compDir 'server.js') -Force
        [ordered]@{ name='rimmate-mcp'; type='module'; version=(Get-Content -Raw (Join-Path $here 'RimMateMCP\package.json') | ConvertFrom-Json).version; main='server.js'; private=$true } |
            ConvertTo-Json | Set-Content -Encoding utf8 -LiteralPath (Join-Path $compDir 'package.json')
        Copy-Item (Join-Path $here 'RimMateMCP\auto-connect.ps1') (Join-Path $compDir 'auto-connect.ps1') -Force
        Copy-Item (Join-Path $here 'RimMateMCP\dsh-autoconnect.mjs') (Join-Path $compDir 'dsh-autoconnect.mjs') -Force
        Copy-Item (Join-Path $here '.agents\skills\rimworld-play\SKILL.md') (Join-Path $compSkillDir 'SKILL.md') -Force

        # Build zero-dependency native .NET Framework 4.x always-online Stdio MCP bridge (RimMateMcp.exe)
        $fxDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
        $fxCsc = Join-Path $fxDir 'csc.exe'
        if (-not (Test-Path $fxCsc)) { throw "NET Framework 4.x csc.exe not found at $fxCsc" }
        $bridgeOut = Join-Path $compDir 'RimMateMcp.exe'
        $bridgeSrc = Join-Path $proj 'Bridge\RimMateMcpBridge.cs'
        $catalogSrc = Join-Path $proj 'Source\Transport\McpToolCatalog.cs'
        & $fxCsc /nologo /target:exe /platform:anycpu /optimize+ /utf8output /codepage:65001 `
            "/out:$bridgeOut" `
            "/r:$(Join-Path $fxDir 'System.dll')" `
            "/r:$(Join-Path $fxDir 'System.Core.dll')" `
            "/r:$(Join-Path $fxDir 'System.Net.Http.dll')" `
            $bridgeSrc $catalogSrc
        if ($LASTEXITCODE -ne 0) { throw "[RimMate] RimMateMcp.exe compile failed (exit $LASTEXITCODE)" }
        $bridgeSizeKb = [Math]::Round((Get-Item $bridgeOut).Length / 1KB, 1)
        Write-Host "[RimMate] compiled native stdio MCP bridge -> $bridgeOut (${bridgeSizeKb} KB)"
    }

    if (-not $NoInstall) {
        # Never delete a local mod's About/PublishedFileId.txt or unrelated user files.
        # New Workshop packages start empty and include only runtime files.
        $dest = if ($PackageRoot) { Join-Path $PackageRoot $name } else { Join-Path $RimWorld ('Mods\' + $name) }
        if ($PackageRoot -and (Test-Path -LiteralPath $dest)) { throw "Package destination already exists: $dest" }
        $files = @('About\About.xml', "Assemblies\$name.dll")
        if ($name -ne 'DemSisWeaponFix' -or (Test-Path -LiteralPath (Join-Path $proj 'About\Preview.png'))) {
            $files += 'About\Preview.png'
        }
        foreach ($folder in 'Defs','Textures') {
            if (-not (Test-Path -LiteralPath (Join-Path $proj $folder))) { continue }
            $filter = if ($folder -eq 'Defs') { '*.xml' } else { '*.png' }
            $files += Get-ChildItem -LiteralPath (Join-Path $proj $folder) -Filter $filter -File -Recurse |
                ForEach-Object { $_.FullName.Substring($proj.Length + 1) }
        }
        if ($name -eq 'RimMate') {
            $files += @('Companion\server.js', 'Companion\package.json', 'Companion\auto-connect.ps1',
                'Companion\dsh-autoconnect.mjs', 'Companion\RimMateMcp.exe', 'Companion\skills\rimworld-play\SKILL.md')
        }
        foreach ($file in $files) {
            $target = Join-Path $dest $file
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            Copy-Item -LiteralPath (Join-Path $proj $file) -Destination $target -Force
        }
        Write-Host "[$name] installed -> $dest"
    }
}

$mods = @('RimMate')
if ($Only.Count -gt 0) { $mods = $Only }
foreach ($m in $mods) { Build-Mod $m }



