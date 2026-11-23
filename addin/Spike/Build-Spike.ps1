# Builds the G1 spike add-in. Needs the per user SDK from scripts\Install-DotnetSdk.ps1.
# Usage: powershell -File addin\Spike\Build-Spike.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $root 'scripts\Lib.psm1') -Force
Import-PdmConfig | Out-Null

$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'
if (-not (Test-Path $dotnet)) { throw 'No .NET SDK found. Run scripts\Install-DotnetSdk.ps1 first.' }
$swDir = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)

$env:DOTNET_ROOT = Split-Path -Parent $dotnet
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
& $dotnet build (Join-Path $PSScriptRoot 'Spike.csproj') -c Release "-p:SwInstallDir=$swDir"
if ($LASTEXITCODE -ne 0) { throw "Build failed ($LASTEXITCODE)" }
Write-PdmLog "Built $(Join-Path $PSScriptRoot 'bin\Release\net48\Frc6147.PdmSpike.dll')"
