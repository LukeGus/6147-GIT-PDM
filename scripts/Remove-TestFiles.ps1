param([switch]$Apply, [string[]]$ApprovedPath)
. (Join-Path $PSScriptRoot 'Vault-Maintenance.ps1')

Open-MaintenanceVault
$test = '(?i)(?:\b(?:PDM Test|G[78](?: add-in)? test|Test Drag|TestDrag)\b|^Test(?:\b|_)|\sTest\.SLD(?:PRT|ASM|DRW)$)'
$live = @(Invoke-VaultGit ls-tree -r --name-only HEAD | Where-Object { $_ -match '\.sld(prt|asm|drw)$' })
$deleted = @(Invoke-Portal "deleted?repo=$repo" | Where-Object { $_.path })
function Find-TestFile([string]$path, [string]$ref) {
    $meta = ".pdm/meta/$path.json"
    $description = ''
    $raw = Invoke-VaultGit ls-tree -r --name-only $ref '--' $meta
    if ($raw) { $raw = Invoke-VaultGit show "${ref}:$meta" }
    if ($raw) { $description = ($raw -join "`n" | ConvertFrom-Json).properties.Description }
    $comment = @(Invoke-VaultGit log $ref --format=%s --diff-filter=AMR '--' $path $meta | Where-Object { $_ -match $test }) | Select-Object -First 1
    if ((Split-Path $path -Leaf) -match $test -or $description -match $test -or $comment) {
        [pscustomobject]@{ Path = $path; Description = $description; TestComment = $comment }
    }
}

$found = @(
    foreach ($path in $live) { Find-TestFile $path HEAD }
    foreach ($row in $deleted) { Find-TestFile $row.path $row.restoreFromCommit }
)
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$tempFolders = @(Get-ChildItem -LiteralPath $tempRoot -Directory -Force |
    Where-Object { $_.Name -like '6147-vault-test-*' -or $_.Name -like '6147-cad-*' })
$data = Join-Path (Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)) 'data'
$jobs = @(Get-ChildItem -LiteralPath $data -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $shop = Join-Path $_.FullName 'shop'
    if (Test-Path -LiteralPath $shop) { Get-ChildItem -LiteralPath $shop -File -Filter '*.json' }
})
$found | Format-Table -AutoSize | Out-Host
$tempFolders.FullName | Out-Host
$jobs.FullName | Out-Host
if (!$Apply) { return }
if (!$ApprovedPath) { throw 'Pass the exact vault paths from the reviewed list.' }
foreach ($candidate in $found) {
    if ($candidate.Path -cnotin $ApprovedPath) { throw "Review this additional match first: $($candidate.Path)" }
}
foreach ($path in $live | Where-Object { $_ -cin $ApprovedPath -and $_ -cin $found.Path }) {
    $detail = Invoke-Portal ("files/by-path?repo=$repo&path=" + [Uri]::EscapeDataString($path))
    if ($detail.file.state -eq 'Released') {
        Invoke-Portal "files/$($detail.file.id)/revise" Post @{ reason = 'Remove an approved PDM test file' } | Out-Null
    }
    Invoke-Pdm checkout $path
    Invoke-Pdm delete -m 'Remove an approved PDM test file' $path
}

$index = Invoke-Portal "index/run?repo=$repo" Post
if ($index.error) { throw 'The portal could not index the cleanup.' }
foreach ($row in (Invoke-Portal "deleted?repo=$repo") | Where-Object { $_.path -cin $ApprovedPath }) {
    Invoke-Portal "admin/deleted/purge?repo=$repo" Post @{ path = $row.path; commit = $row.deletedInCommit } | Out-Null
}
if ((Invoke-Portal "deleted?repo=$repo") | Where-Object { $_.path -cin $ApprovedPath }) {
    throw 'An approved file still appears in Deleted.'
}
if (Invoke-VaultGit ls-tree -r --name-only HEAD | Where-Object { $_ -cin $ApprovedPath }) {
    throw 'An approved file still appears in the vault.'
}

foreach ($job in $jobs) { Remove-Item -LiteralPath $job.FullName -Force }
foreach ($dir in $tempFolders) {
    $resolved = (Resolve-Path -LiteralPath $dir.FullName).ProviderPath
    if ([IO.Path]::GetDirectoryName($resolved) -ne $tempRoot -or
        ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw "Review this TEMP folder by hand: $resolved" }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
Write-Output 'The approved test files are gone from the vault and Deleted.'
