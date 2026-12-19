<#
.SYNOPSIS
Cleanly removes the native Windows 11 Modern Right-Click Context Menu Sparse MSIX package.
#>
param(
    [switch]$RemoveCert,
    [switch]$SkipExplorerRestart
)

$ErrorActionPreference = 'Stop'
$extDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$cerPath = Join-Path $extDir 'FluentDynamicFolderIcons.cer'

$pkg = Get-AppxPackage -Name 'FluentDynamicFolderIcons.ShellExt' -ErrorAction SilentlyContinue
if ($pkg) {
    Write-Host "Removing Windows 11 Modern Context Menu package..." -ForegroundColor Cyan
    $pkg | Remove-AppxPackage
    Write-Host "Removed Folder Color shell extension." -ForegroundColor Green
} else {
    Write-Host "Modern Context Menu package is not currently installed." -ForegroundColor Yellow
}

if ($RemoveCert -and (Test-Path $cerPath)) {
    $certObj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
    $tp = $certObj.Thumbprint
    $elevCmd = "Remove-Item 'Cert:\LocalMachine\Root\$tp' -ErrorAction SilentlyContinue; Remove-Item 'Cert:\LocalMachine\TrustedPeople\$tp' -ErrorAction SilentlyContinue"
    Start-Process powershell.exe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $elevCmd) -Verb RunAs -Wait
}

if (-not $SkipExplorerRestart) {
    Write-Host "Restarting File Explorer to clear shell cache..." -ForegroundColor Yellow
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700
    if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) {
        Start-Process explorer.exe
    }
}
