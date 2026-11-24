param([Parameter(Mandatory)][ValidateCount(3, 3)][string[]]$PartNumber, [string[]]$AbsentPath)
. (Join-Path $PSScriptRoot 'Vault-Maintenance.ps1')
. (Join-Path $PSScriptRoot 'Load-LibraryCad.ps1')
Open-MaintenanceVault
$folder = (Get-PdmConfig LIBRARY_FOLDER) + '/COTS'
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
$testProfile = 'library-reader'
$bash = Join-Path (Split-Path -Parent (Split-Path -Parent (Get-Command git.exe).Source)) 'bin/bash.exe'
& $bash addin/login-second-user.sh addin/out/g11/pdm.exe $testProfile
if ($LASTEXITCODE) { throw 'Could not sign in as the second user.' }
try {
    & $pdm --profile $testProfile --vault $reader setup --folders (Get-PdmConfig LIBRARY_FOLDER)
    if ($LASTEXITCODE) { throw 'The second user could not clone the vault.' }
    if (git -C $reader ls-files | Where-Object { $_ -cin $AbsentPath -or $_ -cin @($AbsentPath | ForEach-Object { ".pdm/meta/$_.json" }) }) {
        throw 'A cleaned test file is present in the fresh clone.'
    }
    foreach ($path in $paths) {
        $original = Join-Path $vault $path
        $fresh = Join-Path $reader $path
        if ((Get-FileHash -LiteralPath $original).Hash -ne (Get-FileHash -LiteralPath $fresh).Hash -or
            (Get-Item -LiteralPath $fresh).Length -le 200) { throw "The second clone did not fetch $path." }
        $copy = Join-Path $author $path
        [IO.Directory]::CreateDirectory((Split-Path -Parent $copy)) | Out-Null
        Copy-Item -LiteralPath $original -Destination $copy
    }
    $authorAsm = Join-Path $author "$folder/Library Fit Check.SLDASM"
    $readerAsm = Join-Path $reader "$folder/Library Fit Check.SLDASM"
    $template = Join-Path $vault ((Get-PdmConfig ADDIN_TEMPLATES_DIR) + '/' + (Get-PdmConfig TEAM_NUMBER) + ' Assembly.asmdot')
    $cad = New-LibraryCad
    try {
        $cad.MakeAssembly($authorAsm, $template, [string[]]@($paths | ForEach-Object { Join-Path $author $_ }))
        Copy-Item -LiteralPath $authorAsm -Destination $readerAsm
        foreach ($path in $paths) { Remove-Item -LiteralPath (Join-Path $author $path) -Force }
        $cad.CheckAssembly($readerAsm, [string[]]@($paths | ForEach-Object { Join-Path $reader $_ }))
    } finally { $cad.Dispose() }
    Write-Output 'SOLIDWORKS resolved all three references from the second user fresh clone.'
} finally {
    & $pdm --profile $testProfile logout | Out-Null
    if (Test-Path -LiteralPath $trial) {
        $resolved = (Resolve-Path -LiteralPath $trial).ProviderPath
        if ([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetFullPath($work)) {
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
