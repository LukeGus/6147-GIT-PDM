# Makes sure the secrets file exists and has every name the scripts use. Safe to run again.
# Only adds missing empty names. Never changes or prints existing values.
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null

$added = Add-PdmSecretNames -Names (Get-PdmSecretNames) -Heading 'Git PDM'
Write-Host "Secrets file: $(Get-PdmSecretsFile)"
Write-Host "Names added: $added"
