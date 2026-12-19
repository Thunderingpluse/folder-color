<#
.SYNOPSIS
Installs the native Windows 11 Modern Right-Click Context Menu ("Folder Color")
using the signed Sparse MSIX package so it appears directly on the FIRST
right-click (no Shift key required).
#>
param(
    [switch]$SkipExplorerRestart
)

$ErrorActionPreference = 'Stop'
$extDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$rootDir = Split-Path -Parent $extDir
$msixPath = Join-Path $extDir 'FluentFolderMenu.msix'
$cerPath = Join-Path $extDir 'FluentDynamicFolderIcons.cer'

if (-not (Test-Path $msixPath)) {
    throw "Missing Sparse MSIX package: $msixPath"
}

# 1. Refresh pythonw_path.txt (UTF-8 WITHOUT BOM so C++ and .bat read it cleanly!)
# Prefer bundled portable runtime\pythonw.exe when installed standalone; fallback to system Python.
$bundledPyw = Join-Path $rootDir 'runtime\pythonw.exe'
if (Test-Path $bundledPyw) {
    $pyw = $bundledPyw
} else {
    $pyw = (& python -c "import sys; from pathlib import Path; p=Path(sys.executable).with_name('pythonw.exe'); print(p if p.exists() else sys.executable)" 2>$null)
}
if ($pyw) {
    $utf8NoBom = New-Object System.Text.UTF8Encoding($false)
    [System.IO.File]::WriteAllText((Join-Path $extDir 'pythonw_path.txt'), $pyw.Trim(), $utf8NoBom)
}

# 2. Ensure our local self-signed certificate is trusted so Windows allows MSIX sideloading
if (Test-Path $cerPath) {
    $certObj = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
    $tp = $certObj.Thumbprint
    $inRoot = Test-Path "Cert:\LocalMachine\Root\$tp"
    $inPeople = Test-Path "Cert:\LocalMachine\TrustedPeople\$tp"

    if (-not ($inRoot -and $inPeople)) {
        Write-Host "Trusting local Fluent Dynamic Folder Icons certificate (requires 1-time UAC approval)..." -ForegroundColor Cyan
        $elevCmd = "Import-Certificate -FilePath '$cerPath' -CertStoreLocation 'Cert:\LocalMachine\Root' | Out-Null; Import-Certificate -FilePath '$cerPath' -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null"
        $proc = Start-Process powershell.exe -ArgumentList @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $elevCmd) -Verb RunAs -Wait -PassThru
        if ($proc.ExitCode -ne 0) {
            throw "Certificate trust step was cancelled or failed (exit code $($proc.ExitCode))."
        }
    }
}

# 3. Remove any previous version cleanly, then register Sparse MSIX for Current User
$existing = Get-AppxPackage -Name 'FluentDynamicFolderIcons.ShellExt' -ErrorAction SilentlyContinue
if ($existing) {
    $existing | Remove-AppxPackage -ErrorAction SilentlyContinue
}

Write-Host "Registering Windows 11 Modern Context Menu (Sparse MSIX)..." -ForegroundColor Cyan
Add-AppxPackage -Path $msixPath -ExternalLocation $extDir

Write-Host "Windows 11 Modern Context Menu installed successfully!" -ForegroundColor Green

if (-not $SkipExplorerRestart) {
    Write-Host "Restarting File Explorer so the new menu appears immediately..." -ForegroundColor Yellow
    Stop-Process -Name explorer -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 700
    if (-not (Get-Process -Name explorer -ErrorAction SilentlyContinue)) {
        Start-Process explorer.exe
    }
}
