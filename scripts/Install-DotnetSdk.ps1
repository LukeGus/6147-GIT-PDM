# Installs the pinned .NET SDK (DOTNET_SDK_VERSION) for the current user. No admin needed.
# Uses Microsoft's official dotnet-install.ps1. Safe to run again.
# Usage: powershell -File scripts\Install-DotnetSdk.ps1
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null

$version = Get-PdmConfig DOTNET_SDK_VERSION
$dir = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet'
$dotnet = Join-Path $dir 'dotnet.exe'

if ((Test-Path $dotnet) -and (& $dotnet --list-sdks | Where-Object { $_ -like "$version *" })) {
    Write-PdmLog ".NET SDK $version is already in $dir"
} else {
    $script = Join-Path $env:TEMP 'dotnet-install.ps1'
    Write-PdmLog 'Downloading dotnet-install.ps1 from Microsoft'
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri 'https://dot.net/v1/dotnet-install.ps1' -OutFile $script
    Write-PdmLog "Installing .NET SDK $version into $dir"
    & $script -Version $version -InstallDir $dir -NoPath
}

# Not added to PATH: the machine dotnet comes first there. Build scripts call this one by full path.
& $dotnet --list-sdks
