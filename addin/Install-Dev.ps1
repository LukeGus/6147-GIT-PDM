# Installs the add-in built by Build-Addin.ps1 for this Windows user (no admin). G9 replaces this with the real installer.
# Copies addin\out to ADDIN_INSTALL_DIR\app, registers the COM class in HKCU and turns on "load at startup" for this user.
# SOLIDWORKS also needs one HKLM key per PC: run Register-Machine.ps1 as admin once.
# Usage: powershell -File addin\Install-Dev.ps1 [-Uninstall]
# Safe to run again. Close SOLIDWORKS first so the DLLs are not in use.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $root 'scripts\Lib.psm1') -Force
Import-PdmConfig | Out-Null
if (-not [Environment]::Is64BitProcess) { throw 'Run this from 64-bit PowerShell. SOLIDWORKS reads the 64-bit registry.' }

$src = Get-Content -Raw (Join-Path $PSScriptRoot 'Pdm.AddIn\PdmAddin.cs')
$clsid = '{' + ([regex]::Match($src, 'Guid\("([0-9A-Fa-f-]{36})"\)').Groups[1].Value.ToUpper()) + '}'
$progId = [regex]::Match($src, 'ProgId\("([^"]+)"\)').Groups[1].Value
$className = 'Frc6147.Pdm.AddIn.PdmAddin'
if ($clsid.Length -ne 38 -or -not $progId) { throw 'Could not read Guid and ProgId from PdmAddin.cs' }

$installDir = Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)
if (Test-Path 'HKCU:\Software\FRC 6147\PDM\Installer') {
    throw 'The portal installer owns this copy. Use Windows Installed apps to remove it.'
}
$appDir = Join-Path $installDir 'app'
$classes = 'HKCU:\Software\Classes'
$clsKey = "$classes\CLSID\$clsid"
$startupKey = "HKCU:\Software\SolidWorks\AddInsStartup\$clsid"

function Set-Default([string]$Path, $Value, [string]$Type = 'String') {
    if (-not (Test-Path $Path)) { New-Item -Path $Path -Force | Out-Null }
    New-ItemProperty -Path $Path -Name '(default)' -Value $Value -PropertyType $Type -Force | Out-Null
}
function Set-Value([string]$Path, [string]$Name, $Value, [string]$Type = 'String') {
    if (-not (Test-Path $Path)) { New-Item -Path $Path -Force | Out-Null }
    New-ItemProperty -Path $Path -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
}

if (Get-Process sldworks -ErrorAction SilentlyContinue) { throw 'Close SOLIDWORKS first, the add-in files may be in use.' }

if ($Uninstall) {
    foreach ($k in $clsKey, "$classes\$progId", $startupKey) {
        if (Test-Path $k) { Remove-Item -Recurse -Force $k; Write-PdmLog "Removed $k" }
    }
    if (Test-Path $appDir) { Remove-Item -Recurse -Force $appDir; Write-PdmLog "Removed $appDir" }
    Write-PdmLog 'Uninstalled for this user. Your vault, sign in and logs stay. Remove the HKLM key with Register-Machine.ps1 -Remove (admin).'
    return
}

$out = Join-Path $PSScriptRoot 'out'
$dll = Join-Path $out 'Frc6147.Pdm.AddIn.dll'
if (-not (Test-Path $dll)) { throw 'Build first: powershell -File addin\Build-Addin.ps1' }
if (Test-Path $appDir) { Remove-Item -Recurse -Force $appDir }
New-Item -ItemType Directory -Force -Path $appDir | Out-Null
Copy-Item -Recurse -Force (Join-Path $out '*') $appDir
# The add-in makes its tab icons again from the new build.
$icons = Join-Path $installDir 'icons'
if (Test-Path $icons) { Remove-Item -Recurse -Force $icons }
$target = Join-Path $appDir 'Frc6147.Pdm.AddIn.dll'
$asmName = [Reflection.AssemblyName]::GetAssemblyName($target)
$version = $asmName.Version.ToString()
# RegAsm style: forward slashes, spaces kept. An escaped %20 makes COM activation fail (found in G1).
$codeBase = 'file:///' + $target.Replace('\', '/')
Write-PdmLog "Installed $version to $appDir"

Set-Default $clsKey $className
Set-Default "$clsKey\ProgId" $progId
Set-Default "$clsKey\Implemented Categories\{62C8FE65-4EBB-45E7-B440-6E39B2CDBF29}" ''
foreach ($k in "$clsKey\InprocServer32", "$clsKey\InprocServer32\$version") {
    if ($k -like '*InprocServer32') {
        Set-Default $k 'mscoree.dll'
        Set-Value $k 'ThreadingModel' 'Both'
    }
    Set-Value $k 'Class' $className
    Set-Value $k 'Assembly' $asmName.FullName
    Set-Value $k 'RuntimeVersion' 'v4.0.30319'
    Set-Value $k 'CodeBase' $codeBase
}
Set-Default "$classes\$progId" $className
Set-Default "$classes\$progId\CLSID" $clsid
Set-Default $startupKey 1 'DWord'
Write-PdmLog "COM class $clsid registered for this user, load at startup on"

if (-not (Test-Path "HKLM:\SOFTWARE\SolidWorks\Addins\$clsid")) {
    Write-PdmLog 'SOLIDWORKS will not see the add-in until the one admin key exists. In PowerShell "Run as administrator":'
    Write-PdmLog "  powershell -ExecutionPolicy Bypass -File `"$(Join-Path $PSScriptRoot 'Register-Machine.ps1')`""
} else {
    Write-PdmLog 'The admin key is there. Start SOLIDWORKS and open the 6147 PDM tab in the task pane.'
}
