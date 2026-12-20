# 等游戏退出后：编译并安装 RimAgent -> 启动游戏
# 用法：.\relaunch.ps1 [-NoLaunch] [-RimWorld <路径>]
param(
    [switch]$NoLaunch,
    [string]$RimWorld = 'D:\SteamLibrary\steamapps\common\RimWorld'
)

$ErrorActionPreference = 'Stop'

$proc = Get-Process -Name RimWorld -ErrorAction SilentlyContinue
if ($proc) {
    Write-Host "游戏还在跑（pid $($proc.Id)），先退出再执行"
    exit 1
}

Start-Sleep -Milliseconds 800
& (Join-Path $PSScriptRoot 'build.ps1') -RimWorld $RimWorld -Only RimAgent
Write-Host '--- installed ---'

if (-not $NoLaunch) {
    $exe = Join-Path $RimWorld 'RimWorld.exe'
    Start-Process -FilePath $exe -WorkingDirectory $RimWorld | Out-Null
    Write-Host 'game launched'
}
