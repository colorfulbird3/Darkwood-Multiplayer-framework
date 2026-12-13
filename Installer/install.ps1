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
# Back up matching DLLs, including those in subfolders. Other files belong to the user.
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

foreach ($source in Get-ChildItem -LiteralPath $payloadRoot -Recurse -File) {
    $relative = $source.FullName.Substring($payloadRoot.Length).TrimStart('\')
    $destination = Join-Path $GameDir $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $destination) -Force | Out-Null
    Copy-Item -LiteralPath $source.FullName -Destination $destination -Force
    Unblock-File -LiteralPath $destination -ErrorAction SilentlyContinue
}

Write-Host "Darkwood Multiplayer Framework $version installation completed." -ForegroundColor Green
Write-Host "Backup: $backupRoot"
