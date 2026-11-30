param(
    [ValidateSet('Library', 'Field', 'KoP')][string]$Content = 'Library',
    [string[]]$PartNumber
)
. (Join-Path $PSScriptRoot 'Vault-Maintenance.ps1')

$Content = 'Library', 'Field', 'KoP' | Where-Object { $_ -eq $Content }
$catalog = Get-Content -Raw -LiteralPath (Join-Path $repoRoot 'vault-seed/library.json') | ConvertFrom-Json
$library = Get-PdmConfig LIBRARY_FOLDER
$season = Get-PdmConfig SEASON
$subsystem = Get-PdmConfig LIBRARY_SUBSYSTEM
$sourceLimit = 1MB * [int](Get-PdmConfig LIBRARY_MAX_DOWNLOAD_MB)
$partLimit = 1MB * [int](Get-PdmConfig LIBRARY_MAX_PART_MB)
$entries = if ($Content -eq 'Library') {
    @($catalog.hardware) + @($catalog.vendor)
} else {
    $subsystem = Get-PdmConfig FIELD_KOP_SUBSYSTEM
    $fieldFolder = (Get-PdmConfig FIELD_KOP_FOLDER).Replace('@SEASON@', $season)
    $partLimit = $sourceLimit = 1MB * [int](Get-PdmConfig LIBRARY_MAX_FIELD_MB)
    @($catalog.seasons.$season.$Content) | Where-Object { $_ }
}
if ($PartNumber) { $entries = @($entries | Where-Object { $_.pn -in $PartNumber }) }
if (!$entries) {
    if ($PartNumber) { throw 'No matching part number in the catalog.' }
    Write-Output "No approved $Content downloads for $season yet."
    return
}

. (Join-Path $PSScriptRoot 'Load-LibraryCad.ps1')
Open-MaintenanceVault
$stage = Join-Path $work 'staging'
[IO.Directory]::CreateDirectory($stage) | Out-Null
$log = Join-Path $work 'library-update.log'
function Write-LibraryLog([string]$message) {
    $line = "$(Get-Date -Format s) $message"
    Add-Content -LiteralPath $log -Value $line -Encoding UTF8
    Write-Host $line
}

# Parts checked in by pdm.exe get no website picture or 3D view, so make them here.
function Add-LibraryPreview([string]$path, $detail) {
    if (@($detail.previews) -contains 'preview.png') { return }
    $oid = $detail.latest.lfsOid
    if ($oid -notmatch '^[0-9a-f]{64}$') { throw "No file content for $path." }
    $full = Join-Path $vault $path
    if ((Get-Item -LiteralPath $full).Length -lt 1024) { Invoke-Pdm get | Out-Null }
    if (!$script:cad) { $script:cad = New-LibraryCad }
    $out = Join-Path $stage ([guid]::NewGuid().ToString('N'))
    [IO.Directory]::CreateDirectory($out) | Out-Null
    $made = $script:cad.Previews($full, $out)
    foreach ($pair in @(@('preview.png', $made[0], 'image/png'), @('preview.glb', $made[1], 'model/gltf-binary'))) {
        if (!$pair[1]) { throw "SOLIDWORKS did not make $($pair[0]) for $path." }
        # A 3D view over the portal limit is left out. The website shows the picture instead.
        if ($pair[0] -eq 'preview.glb' -and (Get-Item -LiteralPath $pair[1]).Length -gt 1MB * [int](Get-PdmConfig PORTAL_MAX_PREVIEW_MB)) {
            Write-LibraryLog "The 3D view of $path is over PORTAL_MAX_PREVIEW_MB, so only the picture is saved."
            continue
        }
        Invoke-WebRequest -UseBasicParsing -DisableKeepAlive -Method Put -Uri "$portal/blobs/$oid/$($pair[0])" -Headers $portalHeaders `
            -ContentType $pair[2] -InFile $pair[1] | Out-Null
    }
    Write-LibraryLog "Saved previews for $path."
}

function Sync-LibraryIndex {
    $index = Invoke-Portal "index/run?repo=$repo" Post
    if ($index.error) { throw 'The portal could not index the vault.' }
}

function Get-StepFile($entry, $folder) {
    $ProgressPreference = 'SilentlyContinue'
    if (!$entry.license -or !$entry.licenseUrl -or !$entry.source -or $entry.sha256 -notmatch '^[0-9A-Fa-f]{64}$') {
        throw 'Source, permission and SHA256 must be recorded.'
    }
    $uri = [uri]$entry.url
    if (!$uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.UserInfo) { throw 'Use a public HTTPS download.' }
    $file = Join-Path $folder 'source.step'
    $download = $file
    if ($entry.zipEntry) { $download = Join-Path $folder 'source.zip' }
    if (!(Test-Path -LiteralPath $download) -or (Get-FileHash -LiteralPath $download).Hash -ne $entry.sha256) {
        Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $download -TimeoutSec 300
    }
    if ((Get-Item -LiteralPath $download).Length -gt $sourceLimit -or (Get-FileHash -LiteralPath $download).Hash -ne $entry.sha256) {
        throw 'Download exceeds the size limit or its SHA256 changed.'
    }
    if ($entry.zipEntry) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($download)
        try {
            $match = @($zip.Entries | Where-Object { $_.FullName -ceq $entry.zipEntry })
            if ($match.Count -ne 1 -or $match[0].Length -gt $sourceLimit -or $entry.zipEntry -notmatch '\.st(e)?p$') {
                throw 'The selected STEP file is missing, repeated or too large.'
            }
            [IO.Compression.ZipFileExtensions]::ExtractToFile($match[0], $file, $true)
        } finally { $zip.Dispose() }
    }
    if ((Get-Content -LiteralPath $file -TotalCount 1).Trim() -ne 'ISO-10303-21;') { throw 'Download is not STEP CAD.' }
    $file
}

$settings = Get-Content -Raw -LiteralPath (Join-Path $vault '.pdm/settings.json') | ConvertFrom-Json
$sub = @($settings.subsystems | Where-Object code -eq $subsystem)
if ($sub.Count -ne 1 -or $sub[0].folder -ne $(if ($Content -eq 'Library') { $library } else { $fieldFolder })) {
    throw 'Run the vault organization migration before importing CAD.'
}
$base = $sub[0].folder
$template = Join-Path $vault ((Get-PdmConfig ADDIN_TEMPLATES_DIR) + '/' + (Get-PdmConfig TEAM_NUMBER) + ' Part.prtdot')
$revision = $settings.revisions.first
$existing = @(Invoke-VaultGit ls-files '--' ".pdm/meta/$base" | Where-Object { $_ -match '\.sldprt\.json$' } |
    ForEach-Object { Get-Content -Raw -LiteralPath (Join-Path $vault $_) | ConvertFrom-Json })
Sync-LibraryIndex
$cad = $null
$failed = 0
try {
    foreach ($entry in $entries) {
        $isVendor = [bool]$entry.url
        $vendor = if ($entry.vendor) { $entry.vendor } else { 'Other' }
        $area = if ($Content -ne 'Library') { "$season/$Content" } elseif ($entry.category) { "$base/$($entry.category)" }
            elseif ($isVendor) { "$base/Electronics" } else { "$base/Hardware" }
        try {
            if ($entry.pn -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]*$' -or $entry.name -notmatch '^[A-Za-z0-9][A-Za-z0-9 .#-]*$' -or
                $vendor -notmatch '^[A-Za-z0-9][A-Za-z0-9 .#-]*$') { throw 'Check the catalog name, vendor and part number.' }
            $notes = if ($isVendor) {
                "Source: $($entry.source). License: $($entry.license) ($($entry.licenseUrl)). Converted to a standalone SOLIDWORKS part. STEP SHA256: $($entry.sha256)."
            } else { 'Team 6147 fit model. Check sizes against the actual hardware.' }
            $known = @($existing | Where-Object {
                $_.path.StartsWith("$base/") -and $_.properties.Vendor -eq $vendor -and $_.properties.'Vendor PN' -eq $entry.pn
            })
            if ($known.Count -gt 1) { throw 'More than one saved part has this vendor number.' }
            if ($known.Count -eq 1) {
                $path = $known[0].path
                if ($known[0].properties.Notes -ne $notes) { throw 'The catalog changed. Revise the saved part before replacing it.' }
            } else {
                $job = Join-Path $stage ([guid]::NewGuid().ToString('N'))
                [IO.Directory]::CreateDirectory($job) | Out-Null
                $step = if ($isVendor) { Get-StepFile $entry $job } else { '' }
                $destination = Join-Path $job 'Part.SLDPRT'
                $number = (Invoke-Pdm number $subsystem part $entry.name | Select-Object -Last 1).Trim()
                $name = if ($isVendor) { "$vendor $($entry.pn) $($entry.name)" } else { $entry.name }
                $path = "$area/$number $name.SLDPRT"
                $card = [ordered]@{
                    Number = $number
                    Name = $entry.name
                    Designer = (Get-PdmConfig GITEA_ADMIN_USER)
                    Subsystem = $sub[0].name
                    Vendor = $vendor
                    'Vendor PN' = $entry.pn
                    Process = 'COTS'
                    Material = $(if ($entry.material) { $entry.material } else { 'Steel' })
                    Revision = $revision
                    Notes = $notes
                }
                if ($isVendor) { $card.Source = $entry.source }
                if (!$script:cad) { $script:cad = New-LibraryCad }
                $configs = $script:cad.Make($step, $destination, $template, [string]$entry.shape, $(if ($entry.mm) { [double[]]@($entry.mm) } else { [double[]]@() }),
                    [string[]]@($card.Keys), [string[]]@($card.Values))
                $limit = $partLimit
                if ($Content -eq 'Library' -and $isVendor -and $entry.sizeClass -eq 'module') {
                    $limit = 1MB * [int](Get-PdmConfig LIBRARY_MAX_MODULE_MB)
                }
                if ((Get-Item -LiteralPath $destination).Length -gt $limit) { throw 'The saved part is too large for this folder.' }
                $target = Join-Path $vault $path
                $meta = Join-Path $vault ".pdm/meta/$path.json"
                $data = [ordered]@{
                    schemaVersion = 1; path = $path; number = $number; kind = 'part'; swVersion = [int](Get-PdmConfig SW_YEAR)
                    properties = $card
                    configurations = @($configs | ForEach-Object { @{ name = $_; properties = @{} } })
                    references = @()
                }
                foreach ($file in $target, $meta) {
                    if (Test-Path -LiteralPath $file) { throw "The reserved file already exists: $path" }
                    [IO.Directory]::CreateDirectory((Split-Path -Parent $file)) | Out-Null
                }
                Copy-Item -LiteralPath $destination -Destination $target
                $json = ($data | ConvertTo-Json -Depth 8).Replace("`r`n", "`n") + "`n"
                [IO.File]::WriteAllText($meta, $json, (New-Object Text.UTF8Encoding $false))
                Invoke-Pdm checkin -m 'Add a curated library part' $path | Out-Host
                Sync-LibraryIndex
            }
            $detail = Invoke-Portal ("files/by-path?repo=$repo&path=" + [uri]::EscapeDataString($path))
            Add-LibraryPreview $path $detail
            if ($detail.file.state -eq 'Released') {
                Write-LibraryLog "Skipped $path (already released)."
                continue
            }
            Invoke-Portal "files/$($detail.file.id)/release" Post @{
                commit = $detail.latest.commit; comment = 'Approved model for team fit checks'; expectedRevision = $revision
            } | Out-Null
            Write-LibraryLog "Released $path."
        } catch {
            $failed++
            Write-LibraryLog "Skipped $($entry.pn). $($_.Exception.Message) (line $($_.InvocationInfo.ScriptLineNumber))"
            if (Invoke-VaultGit status --porcelain) { throw 'Review the interrupted check-in before restarting.' }
        }
    }
} finally { if ($script:cad) { $script:cad.Dispose() } }
if ($failed) { throw "$failed catalog entries could not be imported. See $log." }
