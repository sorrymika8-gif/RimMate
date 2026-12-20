#requires -Version 7.4
# Local packaging only. Never calls Steam, installs a mod or edits the source metadata.
param(
    [string]$Destination,
    [string]$FromCandidate,
    [ValidatePattern('^[1-9][0-9]{0,19}$')][string]$CoreWorkshopId,
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld',
    [switch]$CoreOnly,
    [string]$PreviewPath
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $Destination) { $Destination = Join-Path $repo ('dist\RimAgent-' + (Get-Date -Format 'yyyyMMdd-HHmmss')) }
$Destination = [IO.Path]::GetFullPath($Destination, $PWD.ProviderPath)
if (Test-Path -LiteralPath $Destination) { throw "Please use a fresh output directory: $Destination" }
$out = Join-Path $Destination 'Mods'
$packages = [ordered]@{ RimAgent='rimagent.core' }
if (!$CoreOnly) {
    $packages.GeminiGirl = 'rimagent.geminigirl'
    $packages.DSWhaleGirl = 'ds.whale.girl'
    $packages.GPTDragonGirl = 'rimagent.gptdragongirl'
}
Add-Type -AssemblyName System.Drawing
if ($PreviewPath) {
    $preview = Get-Item -LiteralPath $PreviewPath
    if ($preview.PSIsContainer -or $preview.Length -ge 1MB) { throw 'Expected a PNG preview under 1 MiB.' }
    $img = [Drawing.Image]::FromFile($preview.FullName)
    try {
        if ($img.RawFormat.Guid -ne [Drawing.Imaging.ImageFormat]::Png.Guid) { throw 'Core preview must be PNG.' }
    } finally { $img.Dispose() }
}
if ($FromCandidate) {
    if (!$CoreOnly -and !$CoreWorkshopId) { throw 'Supply the actual CoreWorkshopId when finalizing character packages.' }
    $source = [IO.Path]::TrimEndingDirectorySeparator((Resolve-Path -LiteralPath $FromCandidate).ProviderPath)
    if ($Destination.StartsWith($source + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Use a new output folder outside the candidate.'
    }
    & (Join-Path $PSScriptRoot 'verify-workshop.ps1') -Candidate $source -Package @($packages.Keys)
    New-Item -ItemType Directory -Path $out | Out-Null
    foreach ($name in $packages.Keys) {
        Copy-Item -LiteralPath (Join-Path $source "Mods\$name") -Destination $out -Recurse -Force
    }
} else {
    & (Join-Path $repo 'build.ps1') -RimWorld $RimWorld -PackageRoot $out -Only @($packages.Keys)
}
if ($PreviewPath) {
    Copy-Item -LiteralPath $preview.FullName -Destination (Join-Path $out 'RimAgent\About\Preview.png') -Force
}
$version = (Get-Content -LiteralPath (Join-Path $out 'RimAgent\Companion\package.json') -Raw | ConvertFrom-Json).version
$ids = @{}
$png = 0
$xml = 0
foreach ($name in $packages.Keys) {
    $dir = Join-Path $out $name
    $aboutPath = Join-Path $dir 'About\About.xml'
    [xml]$about = Get-Content -LiteralPath $aboutPath -Raw
    $info = $about.ModMetaData
    if ($info.packageId -ne $packages[$name] -or '1.7' -notin $info.supportedVersions.li) { throw "Bad metadata for $name" }
    if ($name -eq 'RimAgent') {
        if ($info.modVersion -ne $version) { throw 'Core and MCP versions differ' }
        foreach ($scriptName in 'server.js','dsh-autoconnect.mjs') {
            & node --check (Join-Path $dir "Companion\$scriptName")
            if ($LASTEXITCODE -ne 0) { throw "$scriptName parse error" }
        }
    } else {
        $dep = $info.SelectSingleNode("modDependencies/li[packageId='rimagent.core']")
        if (-not $dep -or 'rimagent.core' -notin $info.loadAfter.li) { throw "$name lacks core dependency or load order" }
        if ($CoreWorkshopId) {
            $link = $dep.SelectSingleNode('steamWorkshopUrl')
            if (-not $link) { $link = $dep.AppendChild($about.CreateElement('steamWorkshopUrl')) }
            $link.InnerText = "https://steamcommunity.com/sharedfiles/filedetails/?id=$CoreWorkshopId"
            $about.Save($aboutPath)
        }
    }
    if ((Get-Item -LiteralPath (Join-Path $dir 'About\Preview.png')).Length -ge 1MB) { throw "$name preview exceeds project budget" }
    foreach ($f in Get-ChildItem -LiteralPath $dir -File -Recurse) {
        if (!$f.Length -or $f.Name -in 'PublishedFileId.txt','config.json','build.rsp') { throw "Unexpected file: $f" }
        if ($f.Extension -eq '.xml') {
            $xml++
            [xml]$definition = Get-Content -Raw -LiteralPath $f.FullName
            foreach ($node in $definition.SelectNodes('/Defs/*/defName')) {
                $key = $node.InnerText
                if ($ids.ContainsKey($key)) { throw "Duplicate defName $key in $f and $($ids[$key])" }
                $ids[$key] = $f.Name
            }
        }
        if ($f.Extension -eq '.png') {
            $png++
            $img = [Drawing.Image]::FromFile($f.FullName)
            try { if ($img.Width -lt 1 -or $img.Height -lt 1) { throw "Bad PNG: $f" } } finally { $img.Dispose() }
        }
        if ($f.Extension -in '.dll','.exe') {
            $assemblyName = [Reflection.AssemblyName]::GetAssemblyName($f.FullName)
            if ($assemblyName.Name -ne $f.BaseName) { throw "Unexpected assembly: $f" }
        }
    }
}
$files = @(Get-ChildItem -LiteralPath $out -Recurse -File | Sort-Object FullName)
$files | ForEach-Object {
    (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash + '  ' + [IO.Path]::GetRelativePath($Destination, $_.FullName).Replace('\','/')
} | Set-Content -LiteralPath (Join-Path $Destination 'SHA256SUMS.txt') -Encoding ascii
$check = @{ Candidate = $Destination }
if ($CoreWorkshopId) { $check.CoreWorkshopId = $CoreWorkshopId }
elseif (!$CoreOnly) { Write-Warning 'Core Workshop ID not supplied. Repackage character mods after the core has its real ID.' }
& (Join-Path $PSScriptRoot 'verify-workshop.ps1') @check
Write-Host "[OK] $($packages.Count) packages, $($files.Count) files, $xml XML, $($ids.Count) Def names, $png PNG -> $out"
