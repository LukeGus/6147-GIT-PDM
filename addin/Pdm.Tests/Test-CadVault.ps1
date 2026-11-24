param([Parameter(Mandatory)][string]$Plate, [string]$Stage, [switch]$G12, [switch]$Benchmark)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repoRoot 'scripts/Lib.psm1') -Force
Import-PdmConfig | Out-Null
$plateFile = (Resolve-Path -LiteralPath $Plate).Path
$sw = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$testRepo = Get-PdmConfig $(if ($G12 -or $Benchmark) { 'G12_TEST_REPO' } else { 'PORTAL_TEST_REPO' })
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
$previous = @{}
foreach ($key in @('PDM_SETTINGS', 'PDM_DATA_DIR', 'PDM_TOOLS_DIR', 'PDM_EXE')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
try {
$env:PDM_SETTINGS = Join-Path $work 'settings.json'
$settings | ConvertTo-Json | Set-Content -Encoding UTF8 -LiteralPath $env:PDM_SETTINGS
$env:PDM_DATA_DIR = $work
$env:PDM_TOOLS_DIR = Join-Path $client tools
$env:PDM_EXE = Join-Path $client pdm.exe
$sdk = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet/dotnet.exe'
$output = Join-Path $work 'bin'
& $sdk build (Join-Path $PSScriptRoot 'Live/CadTests.csproj') -c Release "-p:SwInstallDir=$sw" -o $output
if ($LASTEXITCODE) { throw 'CAD test build failed.' }
$mode = if ($Benchmark) { 'benchmark' } elseif ($G12) { 'g12' } else { 'g8' }
& (Join-Path $output 'Frc6147.Pdm.CadTests.exe') (Join-Path $sw 'SLDWORKS.exe') $testRepo $liveRepo $plateFile $mode
if ($LASTEXITCODE) { throw "CAD workflow test failed. The test clone and logs are in $work." }
} finally {
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
}
