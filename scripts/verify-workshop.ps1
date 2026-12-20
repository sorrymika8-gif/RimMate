#requires -Version 7.4
# Read-only comparison with a local release manifest. Does not contact Steam.
param(
    [Parameter(Mandatory)][string]$Candidate,
    [string]$ModsDirectory,
    [ValidateNotNullOrEmpty()]
    [ValidateSet('RimAgent','GeminiGirl','DSWhaleGirl','GPTDragonGirl')]
    [string[]]$Package = @('RimAgent','GeminiGirl','DSWhaleGirl','GPTDragonGirl'),
    [ValidatePattern('^[1-9][0-9]{0,19}$')][string]$CoreWorkshopId,
    [switch]$CoreOnly
)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath $Candidate).ProviderPath
$expected = @{}
foreach ($line in Get-Content -LiteralPath (Join-Path $root 'SHA256SUMS.txt')) {
    if ($line -notmatch '^([a-f0-9]{64})  Mods/((?:RimAgent|GeminiGirl|DSWhaleGirl|GPTDragonGirl)/[^:\\]+)$') {
        throw "Invalid manifest record: $line"
    }
    $rel = $Matches[2]
    $hash = $Matches[1]
    if ($rel.Split('/') -contains '..' -or $expected.ContainsKey($rel)) { throw "Invalid or duplicate path: $rel" }
    $expected[$rel] = $hash
}
# Infer a standalone core only from a core-only manifest and a clean package root.
# Explicit package requests always take precedence, including a four-package check.
if ($CoreOnly) {
    if ($PSBoundParameters.ContainsKey('Package') -and ($Package -ne 'RimAgent')) {
        throw 'CoreOnly cannot be combined with character packages.'
    }
    $Package = @('RimAgent')
}
if (!($expected.Keys -notlike 'RimAgent/*')) {
    if (!$PSBoundParameters.ContainsKey('Package')) { $Package = @('RimAgent') }
    $extra = Get-ChildItem -LiteralPath (Join-Path $root 'Mods') -Force | Where-Object Name -ne 'RimAgent'
    if ($extra) { throw 'Unexpected entry in the standalone core package.' }
}
function Compare-ModContents([string]$Directory, [bool]$Installed) {
    $issues = [Collections.Generic.List[string]]::new()
    $count = 0
    foreach ($name in $Package) {
        $dir = Join-Path $Directory $name
        if (!(Test-Path -LiteralPath $dir -PathType Container)) { $issues.Add("missing directory $name"); continue }
        if ((Get-Item -LiteralPath $dir -Force).LinkType) { throw "Check real folder instead of link: $dir" }
        $required = @('About/About.xml','About/Preview.png',"Assemblies/$name.dll")
        if ($name -eq 'RimAgent') {
            $required += @('Companion/auto-connect.ps1','Companion/dsh-autoconnect.mjs',
                'Companion/package.json','Companion/RimAgentMcp.exe','Companion/server.js',
                'Companion/skills/rimworld-play/SKILL.md','Defs/AI_CharacterBase.xml',
                'Textures/UI/Icons/Xenotypes/RimAgent_AI.png')
            if ($Package.Count -eq 1 -and @($expected.Keys -like 'RimAgent/*').Count -ne $required.Count) {
                throw 'Unexpected file count in core release manifest.'
            }
        }
        foreach ($must in $required) {
            if (!$expected.ContainsKey("$name/$must")) { throw "Incomplete manifest for $name" }
        }
        $seen = @{}
        foreach ($item in Get-ChildItem -LiteralPath $dir -Recurse -Force) {
            $key = [IO.Path]::GetRelativePath($Directory, $item.FullName).Replace('\','/')
            if ($item.LinkType) { $issues.Add("link $key"); continue }
            if ($item.PSIsContainer) { continue }
            if ($Installed -and $key -eq "$name/About/PublishedFileId.txt") {
                $id = (Get-Content -LiteralPath $item.FullName -Raw).Trim()
                if ($id -notmatch '^[1-9][0-9]{0,19}$' -or ($name -eq 'RimAgent' -and $CoreWorkshopId -and $id -ne $CoreWorkshopId)) {
                    $issues.Add("invalid or unexpected Workshop ID in $key")
                } else { Write-Warning "$name has PublishedFileId=$id. Verify the update target before uploading." }
                continue
            }
            if (!$expected.ContainsKey($key)) { $issues.Add("extra $key"); continue }
            $seen[$key] = $true
            if ((Get-FileHash -LiteralPath $item.FullName -Algorithm SHA256).Hash -ne $expected[$key]) {
                $issues.Add("changed $key")
            }
        }
        foreach ($key in $expected.Keys) {
            if ($key.StartsWith("$name/") -and !$seen.ContainsKey($key)) { $issues.Add("missing $key") }
        }
        $count += $seen.Count
        if ($CoreWorkshopId -and $name -ne 'RimAgent' -and $seen.ContainsKey("$name/About/About.xml")) {
            [xml]$about = Get-Content -LiteralPath (Join-Path $dir 'About/About.xml') -Raw
            $link = $about.SelectSingleNode("//modDependencies/li[packageId='rimagent.core']/steamWorkshopUrl")
            if ($link.InnerText -ne "https://steamcommunity.com/sharedfiles/filedetails/?id=$CoreWorkshopId") {
                $issues.Add("wrong or missing core Workshop URL in $name")
            }
        }
    }
    if ($issues.Count) {
        $issues | Sort-Object | ForEach-Object { Write-Host "[DIFF] $_" }
        throw "$($issues.Count) differences in $Directory"
    }
    Write-Host "[OK] $count files in $Directory verified for $($Package -join ', ')"
}
Compare-ModContents (Join-Path $root 'Mods') $false
if ($ModsDirectory) { Compare-ModContents (Resolve-Path -LiteralPath $ModsDirectory).ProviderPath $true }

