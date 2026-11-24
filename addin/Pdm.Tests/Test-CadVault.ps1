param([string]$Plate, [string]$Stage, [switch]$G12, [switch]$Benchmark, [switch]$HandsOn)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repoRoot 'scripts/Lib.psm1') -Force
Import-PdmConfig | Out-Null
$plateFile = if ($HandsOn) { 'unused' } else { (Resolve-Path -LiteralPath $Plate -ErrorAction Stop).Path }
$sw = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$testRepo = Get-PdmConfig $(if ($G12 -or $Benchmark -or $HandsOn) { 'G12_TEST_REPO' } else { 'PORTAL_TEST_REPO' })
$liveRepo = Get-PdmConfig VAULT_REPO
if ($testRepo -eq $liveRepo) { throw 'Choose a separate test repository.' }
$app = if ($Stage) { (Resolve-Path -LiteralPath $Stage).Path } else {
    Join-Path (Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)) 'app'
}
$work = Join-Path $env:TEMP ('6147-vault-test-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $work | Out-Null
$settings = Get-Content -LiteralPath (Join-Path $app 'pdm.settings.json') -Raw | ConvertFrom-Json
$settings.repo = $testRepo
$client = Join-Path $work 'client'
Copy-Item -LiteralPath $app -Destination $client -Recurse
$tailscale = if ($HandsOn) { (Get-Command tailscale.exe -ErrorAction Stop).Source }
if ($HandsOn -and (& $tailscale status --json | ConvertFrom-Json).BackendState -ne 'Running') {
    throw 'Connect Tailscale before running the disconnect test.'
}
$previous = @{}
foreach ($key in @('PDM_SETTINGS', 'PDM_DATA_DIR', 'PDM_TOOLS_DIR', 'PDM_EXE', 'PDM_G12_TAILSCALE')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
try {
$env:PDM_SETTINGS = Join-Path $work 'settings.json'
$settings | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath $env:PDM_SETTINGS
$env:PDM_DATA_DIR = $work
$env:PDM_TOOLS_DIR = Join-Path $client tools
$env:PDM_EXE = Join-Path $client pdm.exe
if ($HandsOn) { $env:PDM_G12_TAILSCALE = $tailscale }
$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet/dotnet.exe'
$output = Join-Path $work 'bin'
& $sdk build (Join-Path $PSScriptRoot 'Live/CadTests.csproj') -c Release "-p:SwInstallDir=$sw" -o $output
if ($LASTEXITCODE) { throw 'CAD test build failed.' }
$mode = if ($HandsOn) { 'hands-on' } elseif ($Benchmark) { 'benchmark' } elseif ($G12) { 'g12' } else { 'g8' }
& (Join-Path $output 'Frc6147.Pdm.CadTests.exe') (Join-Path $sw 'SLDWORKS.exe') $testRepo $liveRepo $plateFile $mode
if ($LASTEXITCODE) { throw "CAD workflow test failed. The test clone and logs are in $work." }
} finally {
    if ($HandsOn -and $env:PDM_G12_TAILSCALE) {
        $state = (& $env:PDM_G12_TAILSCALE status --json | ConvertFrom-Json).BackendState
        if ($state -ne 'Running') { & $env:PDM_G12_TAILSCALE up }
    }
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
