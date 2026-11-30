param(
    [Parameter(Mandatory)][string]$ExpectedVersion,
    [string]$UpdateTo,
    [switch]$CheckVaultLocations
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repo 'scripts/Lib.psm1') -Force
Import-PdmConfig | Out-Null
if (Get-Process SLDWORKS -ErrorAction SilentlyContinue) { throw 'Close SOLIDWORKS before starting this test.' }
$install = Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)
$activeDll = Join-Path $install 'app\Frc6147.Pdm.AddIn.dll'
$swExe = Join-Path (Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)) 'SLDWORKS.exe'
$boot = Join-Path $install 'logs\addin-start.log'

function Get-InstalledVersion {
    try { [Reflection.AssemblyName]::GetAssemblyName($activeDll).Version.ToString(3) }
    catch [IO.IOException] { '' }
}

if ((Get-InstalledVersion) -ne $ExpectedVersion) { throw "Expected $ExpectedVersion before opening SOLIDWORKS." }
$oldLength = 0
if (Test-Path $boot) { $oldLength = (Get-Item -LiteralPath $boot).Length }
$interop = Join-Path (Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)) 'api\redist\SolidWorks.Interop.sldworks.dll'
[Reflection.Assembly]::LoadFrom($interop) | Out-Null
Add-Type -ReferencedAssemblies $interop -TypeDefinition @'
public static class InstalledCadTest {
    public static void Close() {
        ((SolidWorks.Interop.sldworks.ISldWorks)System.Runtime.InteropServices.Marshal.GetActiveObject("SldWorks.Application")).ExitApp();
    }
}
'@
# A normal start, like a student opening SOLIDWORKS. A worker session would skip the add-in on purpose.
$process = Start-Process -FilePath $swExe -PassThru
try {
    $deadline = [DateTime]::UtcNow.AddSeconds(120)
    do {
        if (Test-Path $boot) {
            $read = [IO.File]::Open($boot, 'Open', 'Read', 'ReadWrite')
            try {
                $read.Position = $oldLength
                $reader = New-Object IO.StreamReader($read)
                $startup = $reader.ReadToEnd()
            } finally { $read.Dispose() }
            if ($startup -match '(?m) started\r?$') { break }
        }
        Start-Sleep -Milliseconds 250
    } while ([DateTime]::UtcNow -lt $deadline)
    if ($startup -notmatch '(?m) started\r?$') { throw 'SOLIDWORKS did not load the installed add-in.' }
    Write-Host "PASS: SOLIDWORKS loaded the installed add-in $ExpectedVersion"
    if ($UpdateTo) {
        $setup = Join-Path $install "updates\6147-PDM-$UpdateTo-Setup.exe"
        $deadline = [DateTime]::UtcNow.AddSeconds(90)
        while (-not (Test-Path $setup) -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
        if (-not (Test-Path $setup)) { throw "SOLIDWORKS did not download update $UpdateTo." }
        if ((Get-InstalledVersion) -ne $ExpectedVersion) { throw 'The add-in changed while SOLIDWORKS was still open.' }
        Write-Host "PASS: update $UpdateTo downloaded and waited for SOLIDWORKS to close"
    }
} finally {
    try { [InstalledCadTest]::Close() } catch { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
    $process.WaitForExit(60000) | Out-Null
}
if ($UpdateTo) {
    $deadline = [DateTime]::UtcNow.AddSeconds(90)
    while ((Get-InstalledVersion) -ne $UpdateTo -and [DateTime]::UtcNow -lt $deadline) { Start-Sleep -Milliseconds 500 }
    if ((Get-InstalledVersion) -ne $UpdateTo) { throw "Update $UpdateTo did not install after exit." }
    Write-Host "PASS: $UpdateTo installed after normal SOLIDWORKS exit"
}
if ($CheckVaultLocations) {
    $state = Get-Content -Raw -LiteralPath (Join-Path $install 'solidworks-settings.json') | ConvertFrom-Json
    $templates = Join-Path $state.appliedVault (Get-PdmConfig ADDIN_TEMPLATES_DIR)
    $key = Get-Item -LiteralPath "HKCU:\Software\SolidWorks\SOLIDWORKS $(Get-PdmConfig SW_YEAR)\ExtReferences"
    foreach ($name in 'Document Template Folders','Sheet Format Folders','Material Database Folders','Custom Property Folders','BOM Template Folders') {
        if (($key.GetValue($name) -split ';')[0] -ne $templates) { throw "SOLIDWORKS did not keep the vault path for $name." }
    }
    if (($key.GetValue('Document Folders') -split ';')[0] -ne $state.appliedVault -or $key.GetValue('Use Search Rules') -ne 1) {
        throw 'SOLIDWORKS did not keep the vault reference search settings.'
    }
    Write-Host 'PASS: SOLIDWORKS kept all vault file locations and reference search settings'
}
