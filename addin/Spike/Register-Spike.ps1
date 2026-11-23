# Installs and registers the G1 spike add-in, the same way RegAsm /codebase would, but with a choice of hive.
#   -ComScope User      COM class in HKCU\Software\Classes (no admin)
#   -ComScope Machine   COM class in HKLM\Software\Classes (admin)
#   -AddinScope User    SOLIDWORKS add-in entry in HKCU\Software\SolidWorks\Addins (no admin, not documented)
#   -AddinScope Machine SOLIDWORKS add-in entry in HKLM\Software\SolidWorks\Addins (admin, the documented way)
#   -CopyOnly           only copies a new build into the install folder (keys stay as they are)
#   -Unregister         removes everything this script can write (Machine keys only when run as admin)
# The startup key HKCU\Software\SolidWorks\AddInsStartup\{clsid} is always per user.
# Safe to run again. Close SOLIDWORKS first so the DLL is not locked.
param(
    [ValidateSet('User', 'Machine')][string]$ComScope = 'User',
    [ValidateSet('User', 'Machine')][string]$AddinScope = 'User',
    [switch]$CopyOnly,
    [switch]$Unregister
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $root 'scripts\Lib.psm1') -Force
Import-PdmConfig | Out-Null

if (-not [Environment]::Is64BitProcess) { throw 'Run this from 64-bit PowerShell. SOLIDWORKS reads the 64-bit registry.' }

$src = Get-Content -Raw (Join-Path $PSScriptRoot 'SpikeAddin.cs')
$clsid = '{' + ([regex]::Match($src, 'Guid\("([0-9A-Fa-f-]{36})"\)').Groups[1].Value.ToUpper()) + '}'
$progId = [regex]::Match($src, 'ProgId\("([^"]+)"\)').Groups[1].Value
$className = 'Frc6147.PdmSpike.SpikeAddin'
if ($clsid.Length -ne 38 -or -not $progId) { throw 'Could not read Guid and ProgId from SpikeAddin.cs' }

$isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
    [Security.Principal.WindowsBuiltInRole]::Administrator)
$installDir = Join-Path (Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)) 'Spike'
$startupKey = "HKCU:\Software\SolidWorks\AddInsStartup\$clsid"

function Remove-Key([string]$Path) {
    if (Test-Path $Path) { Remove-Item -Path $Path -Recurse -Force; Write-PdmLog "Removed $Path" }
}

function Set-Default([string]$Path, $Value, [string]$Type = 'String') {
    if (-not (Test-Path $Path)) { New-Item -Path $Path -Force | Out-Null }
    New-ItemProperty -Path $Path -Name '(default)' -Value $Value -PropertyType $Type -Force | Out-Null
}

function Set-Value([string]$Path, [string]$Name, $Value, [string]$Type = 'String') {
    if (-not (Test-Path $Path)) { New-Item -Path $Path -Force | Out-Null }
    New-ItemProperty -Path $Path -Name $Name -Value $Value -PropertyType $Type -Force | Out-Null
}

function Get-Hive([string]$Scope) { if ($Scope -eq 'Machine') { 'HKLM:' } else { 'HKCU:' } }

if ($Unregister) {
    foreach ($hive in 'HKCU:', 'HKLM:') {
        if ($hive -eq 'HKLM:' -and -not $isAdmin) {
            if ((Test-Path "HKLM:\Software\Classes\CLSID\$clsid") -or (Test-Path "HKLM:\Software\SolidWorks\Addins\$clsid")) {
                Write-PdmLog 'Machine keys exist. Run again as admin to remove them.'
            }
            continue
        }
        Remove-Key "$hive\Software\Classes\CLSID\$clsid"
        Remove-Key "$hive\Software\Classes\$progId"
        Remove-Key "$hive\Software\SolidWorks\Addins\$clsid"
    }
    Remove-Key $startupKey
    Write-PdmLog 'Unregistered. Files stay in the install folder.'
    return
}

if (-not $CopyOnly -and ($ComScope -eq 'Machine' -or $AddinScope -eq 'Machine') -and -not $isAdmin) {
    throw 'Machine scope writes to HKLM and needs admin. Open PowerShell with "Run as administrator".'
}

# Copy the build to the per user install folder
$bin = Join-Path $PSScriptRoot 'bin\Release\net48'
$dll = Join-Path $bin 'Frc6147.PdmSpike.dll'
if (-not (Test-Path $dll)) { throw 'Build first: addin\Spike\Build-Spike.ps1' }
if (Get-Process sldworks -ErrorAction SilentlyContinue) { throw 'Close SOLIDWORKS first, the DLL may be in use.' }
New-Item -ItemType Directory -Path $installDir -Force | Out-Null
Copy-Item -Path (Join-Path $bin '*') -Destination $installDir -Recurse -Force
$target = Join-Path $installDir 'Frc6147.PdmSpike.dll'
$asmName = [Reflection.AssemblyName]::GetAssemblyName($target)
$version = $asmName.Version.ToString()
# RegAsm style: forward slashes, spaces kept. An escaped %20 makes COM activation fail with 0x80070002.
$codeBase = 'file:///' + $target.Replace('\', '/')
Write-PdmLog "Installed to $installDir"
if ($CopyOnly) { return }

# COM class, as RegAsm /codebase writes it
$classes = (Get-Hive $ComScope) + '\Software\Classes'
$clsKey = "$classes\CLSID\$clsid"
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
Write-PdmLog "COM class $clsid registered in $classes"

# SOLIDWORKS add-in entry: default 1 = load at startup, plus title and description for the Add-Ins dialog
$addinKey = (Get-Hive $AddinScope) + "\Software\SolidWorks\Addins\$clsid"
Set-Default $addinKey 1 'DWord'
Set-Value $addinKey 'Title' '6147 PDM Spike'
Set-Value $addinKey 'Description' 'G1 test add-in for the 6147 PDM'
Set-Default $startupKey 1 'DWord'
Write-PdmLog "Add-in entry in $addinKey, startup on in $startupKey"
