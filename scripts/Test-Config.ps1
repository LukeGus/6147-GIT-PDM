# Checks the config and the secrets file names. Prints OK or FAIL per check.
# Usage: powershell -File scripts\Test-Config.ps1 [-Path config\other.env]
param([string]$Path)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force

$secretNames = Get-PdmSecretNames

Import-PdmConfig -Path $Path | Out-Null
Write-Host "Config: $(if ($Path) { $Path } elseif ($env:PDM_CONFIG) { $env:PDM_CONFIG } else { 'config\vultr.env' })"
$fails = Assert-PdmConfig

$file = Get-PdmSecretsFile
if (Test-Path -LiteralPath $file) {
    $missing = @($secretNames | Where-Object { -not (Test-PdmSecretDefined $_) })
    if ($missing.Count -eq 0) { Write-Host 'OK    secrets file has all names' }
    else { Write-Host "FAIL  secrets file is missing: $($missing -join ' ')"; $fails++ }
} else {
    Write-Host "FAIL  secrets file not found: $file"; $fails++
}

if ($fails -eq 0) { Write-Host 'All checks passed'; exit 0 }
Write-Host "$fails check(s) failed"
exit 1
