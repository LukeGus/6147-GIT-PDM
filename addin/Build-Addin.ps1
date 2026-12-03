# Builds the add-in, pdm.exe and the tests, and puts a ready to install copy in addin\out.
# Needs the per user .NET SDK (scripts\Install-DotnetSdk.ps1) and SOLIDWORKS for its interop DLLs.
# Usage: powershell -File addin\Build-Addin.ps1 [-Configuration Release] [-NoAddin] [-OutDir out]
#   -NoAddin   skip the SOLIDWORKS add-in (for a PC without SOLIDWORKS: pdm.exe and tests only)
#   -OutDir    folder under addin\ for the staged copy (the tests use out\test)
param(
    [string]$Configuration = 'Release',
    [switch]$NoAddin,
    [string]$OutDir = 'out',
    [string]$BuildVersion,
    [switch]$Released,
    [string]$UpdateCaSha256,
    [byte[]]$UpdateCaDer
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $root 'scripts\Lib.psm1') -Force
Import-PdmConfig | Out-Null

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { throw 'No .NET SDK found. Run scripts\Install-DotnetSdk.ps1 first.' }
$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

& (Join-Path $PSScriptRoot 'tools\Get-Tools.ps1')

$swDir = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$props = @("-p:SwInstallDir=$swDir", "-c", $Configuration)
if ($BuildVersion) {
    if ($BuildVersion -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'Use a version like 0.9.0.' }
    $props += "-p:Version=$BuildVersion"
}
$projects = @('Pdm.Core\Pdm.Core.csproj', 'Pdm.Cli\Pdm.Cli.csproj', 'Pdm.Tests\Pdm.Tests.csproj')
if (-not $NoAddin) { $projects += 'Pdm.AddIn\Pdm.AddIn.csproj' }
foreach ($p in $projects) {
    & $dotnet build (Join-Path $PSScriptRoot $p) @props
    if ($LASTEXITCODE -ne 0) { throw "Build of $p failed ($LASTEXITCODE)" }
}

# Stage: add-in and pdm.exe side by side, tools under tools\, settings from config.
$out = Join-Path $PSScriptRoot $OutDir
if (Test-Path $out) { Remove-Item -Recurse -Force $out }
New-Item -ItemType Directory -Force -Path $out | Out-Null
Copy-Item -Recurse -Force (Join-Path $PSScriptRoot "Pdm.Cli\bin\$Configuration\net48\*") $out
if (-not $NoAddin) {
    Copy-Item -Recurse -Force (Join-Path $PSScriptRoot "Pdm.AddIn\bin\$Configuration\net48\*") $out
}
# The SOLIDWORKS interop DLLs stay next to the add-in, as in G1 (api\redist\redist.txt allows shipping them unchanged).

$tools = Join-Path $out 'tools'
New-Item -ItemType Directory -Force -Path $tools | Out-Null
Copy-Item -Recurse -Force (Join-Path $PSScriptRoot "tools\cache\mingit-$(Get-PdmConfig MINGIT_VERSION)") (Join-Path $tools 'mingit')
Copy-Item -Recurse -Force (Join-Path $PSScriptRoot "tools\cache\git-lfs-$(Get-PdmConfig GIT_LFS_VERSION)") (Join-Path $tools 'git-lfs')
# MinGit's own system config is never read (GIT_CONFIG_NOSYSTEM), but remove its helper so nothing can pick it up.
$sys = Join-Path $tools 'mingit\etc\gitconfig'
if (Test-Path $sys) { Remove-Item -Force $sys }

$settings = [ordered]@{
    giteaUrl               = Get-PdmConfig GITEA_URL
    portalUrl              = Get-PdmConfig PORTAL_URL
    updateUrl              = Get-PdmConfig ADDIN_UPDATE_URL
    updateCaSha256         = $UpdateCaSha256
    released               = [bool]$Released
    installDir             = Get-PdmConfig ADDIN_INSTALL_DIR
    templatesDir           = Get-PdmConfig ADDIN_TEMPLATES_DIR
    templatesRelease       = Get-PdmConfig ADDIN_TEMPLATES_RELEASE
    libraryDir             = Get-PdmConfig LIBRARY_FOLDER
    libraryMaxPartMb       = [int](Get-PdmConfig LIBRARY_MAX_PART_MB)
    libraryMaxModuleMb     = [int](Get-PdmConfig LIBRARY_MAX_MODULE_MB)
    libraryMaxDownloadMb   = [int](Get-PdmConfig LIBRARY_MAX_DOWNLOAD_MB)
    solidWorksYear         = [int](Get-PdmConfig SW_YEAR)
    org                    = Get-PdmConfig GITEA_ORG
    repo                   = Get-PdmConfig VAULT_REPO
    branch                 = Get-PdmConfig VAULT_BRANCH
    vaultPath              = Get-PdmConfig VAULT_PATH
    vaultFallback          = Get-PdmConfig VAULT_FALLBACK
    lfsConcurrentTransfers = [int](Get-PdmConfig LFS_CONCURRENT_TRANSFERS)
    lfsMaxRetries          = [int](Get-PdmConfig LFS_MAX_RETRIES)
    lfsPruneDays           = [int](Get-PdmConfig LFS_PRUNE_DAYS)
    maxFileMb              = [int](Get-PdmConfig LFS_MAX_FILE_MB)
    logDir                 = Get-PdmConfig ADDIN_LOG_DIR
    logKeepDays            = [int](Get-PdmConfig ADDIN_LOG_KEEP_DAYS)
    userEmailDomain        = Get-PdmConfig USER_EMAIL_DOMAIN
    teamNumber             = [int](Get-PdmConfig TEAM_NUMBER)
    archiveDir             = Get-PdmConfig ARCHIVE_DIR
}
$json = $settings | ConvertTo-Json
[IO.File]::WriteAllText((Join-Path $out 'pdm.settings.json'), $json, (New-Object Text.UTF8Encoding $false))
if ($UpdateCaDer) { [IO.File]::WriteAllBytes((Join-Path $out 'pdm-update-ca.cer'), $UpdateCaDer) }
Write-PdmLog "Staged in $out"
