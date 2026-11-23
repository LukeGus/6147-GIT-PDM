# The one admin step per PC: SOLIDWORKS only reads its add-in list from HKLM\SOFTWARE\SolidWorks\Addins (G1).
# Writes three values and no path, so it never changes between versions. Run in PowerShell "Run as administrator".
# Usage: powershell -ExecutionPolicy Bypass -File addin\Register-Machine.ps1 [-Remove]
param([switch]$Remove)
$ErrorActionPreference = 'Stop'
if (-not [Environment]::Is64BitProcess) { throw 'Run this from 64-bit PowerShell. SOLIDWORKS reads the 64-bit registry.' }
$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $isAdmin) { throw 'This writes to HKLM and needs admin. Open PowerShell with "Run as administrator".' }

$src = Get-Content -Raw (Join-Path $PSScriptRoot 'Pdm.AddIn\PdmAddin.cs')
$clsid = '{' + ([regex]::Match($src, 'Guid\("([0-9A-Fa-f-]{36})"\)').Groups[1].Value.ToUpper()) + '}'
if ($clsid.Length -ne 38) { throw 'Could not read the Guid from PdmAddin.cs' }
$key = "HKLM:\SOFTWARE\SolidWorks\Addins\$clsid"

if ($Remove) {
    if (Test-Path $key) { Remove-Item -Recurse -Force $key; Write-Host "Removed $key" } else { Write-Host 'Nothing to remove.' }
    return
}
if (-not (Test-Path $key)) { New-Item -Path $key -Force | Out-Null }
New-ItemProperty -Path $key -Name '(default)' -Value 1 -PropertyType DWord -Force | Out-Null
New-ItemProperty -Path $key -Name 'Title' -Value '6147 PDM' -PropertyType String -Force | Out-Null
New-ItemProperty -Path $key -Name 'Description' -Value 'Check files in and out of the FRC 6147 vault' -PropertyType String -Force | Out-Null
Write-Host "Done: $key"
