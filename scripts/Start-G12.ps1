param([switch]$Prepare, [switch]$Cleanup, [switch]$Install)
$ErrorActionPreference = 'Stop'

if ($Prepare) {
    Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
    Import-PdmConfig | Out-Null
    $version = Get-PdmConfig ADDIN_VERSION
    $root = Split-Path -Parent $PSScriptRoot
    $stage = Join-Path $root "addin/out/g9-stage-$version"
    $package = Join-Path $root "addin/out/g9-package-$version/6147-PDM-$version-Setup.exe"
    $settings = Get-Content -Raw -LiteralPath (Join-Path $stage 'pdm.settings.json') | ConvertFrom-Json
    $testRepo = Get-PdmConfig G12_TEST_REPO
    if ($testRepo -eq $settings.repo -or $testRepo -notmatch '^pdm-[a-z0-9-]+-test$') { throw 'Choose a disposable G12 repo.' }
    $settings.repo = $testRepo
    $profileDir = Get-PdmConfig G12_PROFILE_DIR
    if ($profileDir -notmatch '^%LOCALAPPDATA%\\[A-Za-z0-9][A-Za-z0-9 ._-]*$') { throw 'Use one G12 folder under LOCALAPPDATA.' }
    $settings.vaultPath = "$profileDir\Vault"
    $settings.vaultFallback = $settings.vaultPath
    $settings.logDir = "$profileDir\Logs"
    $settings.updateCaSha256 = ''
    $shared = Expand-PdmPath (Get-PdmConfig G12_SHARED_DIR)
    New-Item -Path $shared -ItemType Directory -Force | Out-Null
    $settings | Add-Member -NotePropertyName 'g12Version' -NotePropertyValue $version
    $settings | Add-Member -NotePropertyName 'g12ProfileDir' -NotePropertyValue $profileDir
    $settings | Add-Member -NotePropertyName 'g12SolidWorks' -NotePropertyValue (Join-Path (Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)) 'SLDWORKS.exe')
    [IO.File]::WriteAllText((Join-Path $shared 'g12.settings.json'), ($settings | ConvertTo-Json))
    Copy-Item -LiteralPath $PSCommandPath,$package -Destination $shared -Force
    Write-Output $shared
    return
}

if (Get-Process sldworks -ErrorAction SilentlyContinue | Where-Object { $_.SessionId -eq (Get-Process -Id $PID).SessionId }) {
    throw 'Close SOLIDWORKS in this Windows account first.'
}
$settingsFile = Join-Path $PSScriptRoot 'g12.settings.json'
$settings = Get-Content -Raw -LiteralPath $settingsFile | ConvertFrom-Json
if ($settings.repo -notmatch '^pdm-[a-z0-9-]+-test$' -or $settings.g12ProfileDir -notmatch '^%LOCALAPPDATA%\\[A-Za-z0-9][A-Za-z0-9 ._-]*$') {
    throw 'These settings must point to a dedicated G12 test repo and folder.'
}
$work = [Environment]::ExpandEnvironmentVariables($settings.g12ProfileDir)
if ($Install) {
    $identity = [Security.Principal.WindowsIdentity]::GetCurrent()
    $principal = New-Object Security.Principal.WindowsPrincipal($identity)
    if ($principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Use the standard Windows rehearsal account.'
    }
    $version = $settings.g12Version
    if ($version -notmatch '^\d+\.\d+\.\d+$') { throw 'Invalid rehearsal build version.' }
    $package = Join-Path $PSScriptRoot "6147-PDM-$version-Setup.exe"
    $setup = Start-Process -FilePath $package -ArgumentList '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-' `
        -WindowStyle Hidden -Wait -PassThru
    if ($setup.ExitCode -ne 0) { throw "Installer exit code $($setup.ExitCode)." }
    Write-Output "Installed 6147 PDM $version as $($identity.Name)."
    return
}
if ($Cleanup) {
    if (Test-Path -LiteralPath $work) {
        $resolved = (Resolve-Path -LiteralPath $work).ProviderPath
        if ([IO.Path]::GetDirectoryName($resolved) -ne [IO.Path]::GetFullPath($env:LOCALAPPDATA) -or
            ((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Check the G12 folder path.' }
        Remove-Item -LiteralPath $resolved -Force -Recurse
    }
    return
}
$app = Join-Path ([Environment]::ExpandEnvironmentVariables($settings.installDir)) 'app'
$addin = Join-Path $app 'Frc6147.Pdm.AddIn.dll'
if (!(Test-Path -LiteralPath $addin) -or (Get-Item -LiteralPath $addin).VersionInfo.FileVersion -ne ($settings.g12Version + '.0')) {
    throw "Install the G12 setup file in this Windows account first."
}
$env:PDM_SETTINGS = $settingsFile
$env:PDM_DATA_DIR = Join-Path $work 'Data'
Start-Process -FilePath $settings.g12SolidWorks -WindowStyle Normal
