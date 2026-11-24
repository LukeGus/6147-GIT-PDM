param([string]$Plate, [string]$Stage, [switch]$G12, [switch]$Benchmark, [switch]$HandsOn, [string]$WindowsUser, [switch]$UiChecks)
$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $repoRoot 'scripts/Lib.psm1') -Force
Import-PdmConfig | Out-Null
if ($WindowsUser -and !$HandsOn) { throw 'Use -WindowsUser with -HandsOn.' }
$plateFile = if ($HandsOn -or $UiChecks) { 'unused' } else { (Resolve-Path -LiteralPath $Plate -ErrorAction Stop).Path }
$sw = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$testRepo = Get-PdmConfig $(if ($G12 -or $Benchmark -or $HandsOn -or $UiChecks) { 'G12_TEST_REPO' } else { 'PORTAL_TEST_REPO' })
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
foreach ($key in @('PDM_SETTINGS', 'PDM_DATA_DIR', 'PDM_TOOLS_DIR', 'PDM_EXE', 'PDM_G12_TAILSCALE',
        'PDM_G14_WINDOWS_USER', 'PDM_G14_PEER_EXE', 'PDM_G14_PEER_SETTINGS')) {
    $previous[$key] = [Environment]::GetEnvironmentVariable($key)
}
$peerToken = $null
$peerFiles = $null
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
$mode = if ($HandsOn) { 'hands-on' } elseif ($UiChecks) { 'ui-checks' } elseif ($Benchmark) { 'benchmark' } elseif ($G12) { 'g12' } else { 'g8' }
$runner = Join-Path $output 'Frc6147.Pdm.CadTests.exe'
$runArgs = @((Join-Path $sw 'SLDWORKS.exe'), $testRepo, $liveRepo, $plateFile, $mode)
if ($WindowsUser) {
    $account = Get-LocalUser -Name $WindowsUser
    if ($account.Description -ne 'Temporary 6147 PDM rehearsal account') { throw 'Use the temporary rehearsal account.' }
    $shared = (Resolve-Path -LiteralPath (Expand-PdmPath (Get-PdmConfig G12_SHARED_DIR))).Path
    $peerFiles = Join-Path $shared ('runtime-' + [guid]::NewGuid().ToString('N'))
    Copy-Item -LiteralPath $output -Destination $peerFiles -Recurse
    $env:PDM_G14_WINDOWS_USER = $WindowsUser
    $env:PDM_G14_PEER_EXE = Join-Path $peerFiles 'Frc6147.Pdm.CadTests.exe'
    $env:PDM_G14_PEER_SETTINGS = Join-Path $shared 'g12.settings.json'
    $peerSettings = Get-Content -Raw -LiteralPath $env:PDM_G14_PEER_SETTINGS | ConvertFrom-Json
    if ($peerSettings.repo -ne $testRepo) { throw 'Prepare the matching rehearsal settings first.' }

    $login = Get-PdmConfig PORTAL_E2E_USER
    $basic = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($login + ':' + (Get-PdmSecret PORTAL_E2E_PASSWORD)))
    $peerHeaders = @{ Authorization = 'Basic ' + $basic }
    $peerTokens = (Get-PdmConfig GITEA_URL) + "api/v1/users/$login/tokens"
    $tokenSpec = @{ name = 'pdm-g14-' + [guid]::NewGuid().ToString('N'); scopes = @('read:user', 'write:repository') }
    $peerToken = Invoke-RestMethod -Method Post -Uri $peerTokens -Headers $peerHeaders -ContentType 'application/json' -Body ($tokenSpec | ConvertTo-Json -Compress) -TimeoutSec 15
    @((Get-PdmSecret G14_WINDOWS_TEST_PASSWORD), $peerToken.sha1) | & $runner @runArgs
}
else {
    & $runner @runArgs
}
if ($LASTEXITCODE) { throw "CAD workflow test failed. The test clone and logs are in $work." }
} finally {
    if ($HandsOn -and $env:PDM_G12_TAILSCALE) {
        $state = (& $env:PDM_G12_TAILSCALE status --json | ConvertFrom-Json).BackendState
        if ($state -ne 'Running') { & $env:PDM_G12_TAILSCALE up }
    }
    foreach ($key in $previous.Keys) { [Environment]::SetEnvironmentVariable($key, $previous[$key]) }
    if ($peerToken) {
        Invoke-RestMethod -Method Delete -Uri "$peerTokens/$($peerToken.id)" -Headers $peerHeaders -TimeoutSec 15 | Out-Null
    }
    if ($peerFiles -and (Test-Path -LiteralPath $peerFiles)) {
        $resolved = (Resolve-Path -LiteralPath $peerFiles).Path
        if ((Split-Path -Parent $resolved) -eq $shared -and (Split-Path -Leaf $resolved) -match '^runtime-[a-f0-9]{32}$' -and
            !((Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            for ($try = 1; ; $try++) {
                try { Remove-Item -LiteralPath $resolved -Recurse -Force -ErrorAction Stop; break }
                catch { if ($try -ge 10) { throw }; Start-Sleep -Seconds 3 }
            }
        }
    }
}
