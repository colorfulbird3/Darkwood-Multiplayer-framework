param([string]$GameDir)

$ErrorActionPreference = 'Stop'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new()
$packageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$payloadRoot = Join-Path $packageRoot 'Payload'
$versionFile = Join-Path $payloadRoot 'dmf-version.txt'
$version = if (Test-Path -LiteralPath $versionFile) { (Get-Content -LiteralPath $versionFile -Raw).Trim() } else { 'unknown' }

function Test-DarkwoodDirectory([string]$Path) {
    if ([string]::IsNullOrWhiteSpace($Path)) { return $false }
    return (Test-Path -LiteralPath (Join-Path $Path 'Darkwood.exe')) -and (Test-Path -LiteralPath (Join-Path $Path 'Darkwood_Data'))
}

if (-not (Test-DarkwoodDirectory $GameDir)) {
    $parent = Split-Path $packageRoot -Parent
    if (Test-DarkwoodDirectory $parent) { $GameDir = $parent }
}

while (-not (Test-DarkwoodDirectory $GameDir)) {
    Write-Host 'Enter the Darkwood game directory, for example F:\SteamLibrary\steamapps\common\Darkwood' -ForegroundColor Yellow
    $GameDir = (Read-Host 'Darkwood directory').Trim().Trim('"')
}

$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
if (Get-Process Darkwood -ErrorAction SilentlyContinue) { throw 'Darkwood is running. Close the game completely, then run the installer again.' }

$backupRoot = Join-Path $GameDir ('DarkwoodMP_Backup\' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
# 泛化清理：删除 BepInEx/plugins 下所有历史 DMF / Mirror 残留（含子目录、含名单外旧文件，如早期
# Bootstrap/Inventory/Rendering、单 DLL 版、Mirror 时代等），先备份再删——保证从任意旧版本一键升级不冲突。
# 只匹配 DarkwoodMultiplayer* / Mirror*，其它模组文件不受影响。
$legacyPatterns = @('DarkwoodMultiplayer*.dll', 'Mirror*.dll')
$pluginRoot = Join-Path $GameDir 'BepInEx\plugins'
foreach ($pattern in $legacyPatterns) {
    $legacyFiles = @(Get-ChildItem -LiteralPath $pluginRoot -Filter $pattern -Recurse -File -ErrorAction SilentlyContinue)
    foreach ($file in $legacyFiles) {
        if ($file -eq $null) { continue }
        $rel = $file.FullName.Substring($pluginRoot.Length).TrimStart('\')
        $dest = Join-Path (Join-Path $backupRoot 'BepInEx\plugins') $rel
        New-Item -ItemType Directory -Path (Split-Path -Parent $dest) -Force | Out-Null
        Copy-Item -LiteralPath $file.FullName -Destination $dest -Force
        Remove-Item -LiteralPath $file.FullName -Force
        Write-Host "removed legacy: $rel"
    }
}
# 顺带清理历史遗留的 plugins 下 DMF/Mirror 空目录（若有）
Get-ChildItem -LiteralPath $pluginRoot -Directory -ErrorAction SilentlyContinue | Where-Object { $_.Name -like 'DarkwoodMultiplayer*' -or $_.Name -like 'Mirror*' } | ForEach-Object { Remove-Item -LiteralPath $_.FullName -Recurse -Force -ErrorAction SilentlyContinue }

foreach ($source in Get-ChildItem -LiteralPath $payloadRoot -Recurse -File) {
    $relative = $source.FullName.Substring($payloadRoot.Length).TrimStart('\')
    $destination = Join-Path $GameDir $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $source.FullName -Destination $destination -Force
    Unblock-File -LiteralPath $destination -ErrorAction SilentlyContinue
}

Write-Host "Darkwood Multiplayer Framework $version installation completed." -ForegroundColor Green
Write-Host "Backup: $backupRoot"
