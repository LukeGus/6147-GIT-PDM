param([Parameter(Mandatory)][ValidateCount(3, 3)][string[]]$PartNumber, [string[]]$AbsentPath)
. (Join-Path $PSScriptRoot 'Vault-Maintenance.ps1')
. (Join-Path $PSScriptRoot 'Load-LibraryCad.ps1')
Open-MaintenanceVault
$folder = (Get-PdmConfig LIBRARY_FOLDER) + '/Electronics'
$paths = @(Invoke-VaultGit ls-files '--' ".pdm/meta/$folder" | ForEach-Object {
    $meta = Get-Content -Raw -LiteralPath (Join-Path $vault $_) | ConvertFrom-Json
    if ($meta.properties.'Vendor PN' -in $PartNumber) { $meta.path }
})
if ($paths.Count -ne 3) { throw 'Expected three vendor parts in the vault.' }
foreach ($path in $paths) {
    $detail = Invoke-Portal ("files/by-path?repo=$repo&path=" + [uri]::EscapeDataString($path))
    if ($detail.file.state -ne 'Released' -or $detail.latest.metaError) { throw "Check release and data card for $path." }
}
$trial = Join-Path $work ('check-' + [guid]::NewGuid().ToString('N'))
$author = Join-Path $trial 'author'
$reader = Join-Path $trial 'reader'
$liveReader = Join-Path $trial 'live'
$testProfile = 'library-reader'
$fixtureProfile = 'library-fixture-admin'
$oldSettings = $env:PDM_SETTINGS
$bash = Join-Path (Split-Path -Parent (Split-Path -Parent (Get-Command git.exe).Source)) 'bin/bash.exe'
Set-PdmTestAccounts on
Push-Location $repoRoot
try {
    & $bash addin/login-second-user.sh addin/out/g11/pdm.exe $testProfile
    if ($LASTEXITCODE) { throw 'Could not sign in as the second user.' }
} catch { Set-PdmTestAccounts off; throw } finally { Pop-Location }
function Invoke-TestPdm([string]$login, [string]$clone) {
    & $pdm --profile $login --vault $clone @args
    if ($LASTEXITCODE) { throw "pdm.exe $($args[0]) failed during the library check." }
}
try {
    Invoke-TestPdm $testProfile $liveReader setup --folders (Get-PdmConfig LIBRARY_FOLDER)
    $absent = @($AbsentPath) + @($AbsentPath | ForEach-Object { ".pdm/meta/$_.json" })
    if (git -C $liveReader ls-files | Where-Object { $_ -cin $absent }) {
        throw 'A cleaned test file is present in the fresh clone.'
    }
    foreach ($path in $paths) {
        $original = Join-Path $vault $path
        $fresh = Join-Path $liveReader $path
        if ((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $fresh).Hash -or
            (Get-Item -LiteralPath $fresh).Length -le 200) { throw "The second clone did not fetch $path." }
    }

    $settingsFile = if ($oldSettings) { $oldSettings } else { Join-Path (Split-Path -Parent $pdm) 'pdm.settings.json' }
    $fixtureSettings = Get-Content -Raw -LiteralPath $settingsFile | ConvertFrom-Json
    $fixtureSettings.repo = Get-PdmConfig PORTAL_TEST_REPO
    $env:PDM_SETTINGS = Join-Path $trial 'fixture-settings.json'
    [IO.File]::WriteAllText($env:PDM_SETTINGS, ($fixtureSettings | ConvertTo-Json))
    Get-PdmSecret GITEA_ADMIN_TOKEN | & $pdm --profile $fixtureProfile login --token-stdin
    if ($LASTEXITCODE) { throw 'Could not sign in to write the test assembly.' }
    Invoke-TestPdm $fixtureProfile $author setup --folders (Get-PdmConfig LIBRARY_FOLDER)
    $sample = "$folder/G11-" + [guid]::NewGuid().ToString('N').Substring(0, 8)
    [IO.Directory]::CreateDirectory((Join-Path $author $sample)) | Out-Null
    $parts = @(
        foreach ($path in $paths) {
            $reference = "$sample/" + (Split-Path -Leaf $path)
            Copy-Item -LiteralPath (Join-Path $liveReader $path) -Destination (Join-Path $author $reference)
            $reference
        }
    )
    $assembly = "$sample/Library Fit Check.SLDASM"
    $template = Join-Path $vault ((Get-PdmConfig ADDIN_TEMPLATES_DIR) + '/' + (Get-PdmConfig TEAM_NUMBER) + ' Assembly.asmdot')
    $cad = New-LibraryCad
    try {
        $cad.MakeAssembly((Join-Path $author $assembly), $template, [string[]]@($parts | ForEach-Object { Join-Path $author $_ }))
        Invoke-TestPdm $fixtureProfile $author checkin -m 'G11 library fit check' @parts $assembly
        Invoke-TestPdm $testProfile $reader setup --folders (Get-PdmConfig LIBRARY_FOLDER)
        foreach ($path in $parts + $assembly) {
            $source = Join-Path $author $path
            if ((Get-FileHash -LiteralPath $source).Hash -ne (Get-FileHash -LiteralPath (Join-Path $reader $path)).Hash) {
                throw "The test clone did not fetch the checked in file $path."
            }
            Remove-Item -LiteralPath $source -Force
        }
        $cad.CheckAssembly((Join-Path $reader $assembly), [string[]]@($parts | ForEach-Object { Join-Path $reader $_ }))
    } finally { $cad.Dispose() }
    Write-Output 'SOLIDWORKS resolved all three references from the second user fresh clone.'
} finally {
    if ($env:PDM_SETTINGS -ne $oldSettings) { & $pdm --profile $fixtureProfile logout | Out-Null }
    $env:PDM_SETTINGS = $oldSettings
    & $pdm --profile $testProfile logout | Out-Null
    Set-PdmTestAccounts off
    if (Test-Path -LiteralPath $trial) {
        $resolved = (Resolve-Path -LiteralPath $trial).ProviderPath
        if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetFullPath($work)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
