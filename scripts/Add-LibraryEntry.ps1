# Adds or updates one vendor part in vault-seed/library.json. It downloads the file, checks it is STEP CAD,
# and pins its SHA256 and size. Run Update-Library.ps1 after to put the part in the vault. Safe to run again.
# Example:
#   powershell -File scripts/Add-LibraryEntry.ps1 -Url https://www.revrobotics.com/content/cad/REV-11-2158.STEP `
#     -Vendor 'REV Robotics' -Pn REV-11-2158 -Name 'SPARK MAX Motor Controller' -Category 'Electronics/Motor controllers' `
#     -Source https://www.revrobotics.com/rev-11-2158/
param(
    [Parameter(Mandatory)][string]$Url,
    [Parameter(Mandatory)][string]$Vendor,
    [Parameter(Mandatory)][string]$Pn,
    [Parameter(Mandatory)][string]$Name,
    [Parameter(Mandatory)][string]$Category,
    [Parameter(Mandatory)][string]$Source,
    [string]$License = 'Team use only, not shared outside the team',
    [string]$LicenseUrl = $Source,
    [string]$Material = 'Mixed',
    [ValidateSet('', 'module')][string]$SizeClass = '',
    [string]$ZipEntry = ''
)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null
$repoRoot = Split-Path -Parent $PSScriptRoot
$catalogPath = Join-Path $repoRoot 'vault-seed/library.json'
$categories = @(
    'Electronics/Motors', 'Electronics/Motor controllers', 'Electronics/Sensors', 'Electronics/Power and control',
    'Motion/Gearboxes', 'Motion/Swerve', 'Motion/Wheels', 'Motion/Sprockets and chain', 'Motion/Pulleys and belts',
    'Motion/Gears', 'Motion/Bearings', 'Motion/Shafts and hubs', 'Structure/Tube and channel', 'Structure/Brackets and gussets',
    'Hardware/Screws', 'Hardware/Nuts and washers', 'Hardware/Rivets', 'Hardware/Standoffs and spacers',
    'Hardware/Shaft collars', 'Hardware/Bearings', 'Other')
if ($Category -cnotin $categories) { throw "Pick one of these categories: $($categories -join ', ')" }
if ($Pn -notmatch '^[A-Za-z0-9][A-Za-z0-9.-]*$' -or $Name -notmatch '^[A-Za-z0-9][A-Za-z0-9 .#-]*$' -or
    $Vendor -notmatch '^[A-Za-z0-9][A-Za-z0-9 .#-]*$') { throw 'Use letters, numbers, spaces, dots, # and dashes in the name, vendor and part number.' }
foreach ($link in $Url, $Source, $LicenseUrl) {
    $uri = [uri]$link
    if (!$uri.IsAbsoluteUri -or $uri.Scheme -ne 'https' -or $uri.UserInfo) { throw "Use a public HTTPS link: $link" }
}

$limit = 1MB * [int](Get-PdmConfig LIBRARY_MAX_DOWNLOAD_MB)
$work = Join-Path ([IO.Path]::GetTempPath()) ('pdm-entry-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($work) | Out-Null
try {
    $file = Join-Path $work 'download'
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $file -TimeoutSec 600
    if ((Get-Item -LiteralPath $file).Length -gt $limit) { throw 'The download is over LIBRARY_MAX_DOWNLOAD_MB.' }
    $sha = (Get-FileHash -LiteralPath $file).Hash
    $step = $file
    if ($ZipEntry) {
        Add-Type -AssemblyName System.IO.Compression.FileSystem
        $zip = [IO.Compression.ZipFile]::OpenRead($file)
        try {
            $match = @($zip.Entries | Where-Object { $_.FullName -ceq $ZipEntry })
            if ($match.Count -ne 1) { throw "The ZIP has no single $ZipEntry. It has: $(@($zip.Entries.FullName) -join ', ')" }
            $step = Join-Path $work 'source.step'
            [IO.Compression.ZipFileExtensions]::ExtractToFile($match[0], $step, $true)
        } finally { $zip.Dispose() }
    }
    if ((Get-Content -LiteralPath $step -TotalCount 1).Trim() -ne 'ISO-10303-21;') { throw 'The download is not STEP CAD.' }
} finally { Remove-Item -Recurse -Force -LiteralPath $work -ErrorAction SilentlyContinue }

$entry = [ordered]@{ name = $Name }
if ($SizeClass) { $entry.sizeClass = $SizeClass }
$entry.vendor = $Vendor
$entry.pn = $Pn
$entry.category = $Category
$entry.material = $Material
$entry.source = $Source
$entry.license = $License
$entry.licenseUrl = $LicenseUrl
$entry.url = $Url
if ($ZipEntry) { $entry.zipEntry = $ZipEntry }
$entry.sha256 = $sha

# Edit the text so the rest of the catalog keeps its layout.
$text = [IO.File]::ReadAllText($catalogPath).Replace("`r`n", "`n")
$catalog = $text | ConvertFrom-Json
$json = ($entry | ConvertTo-Json -Compress)
$block = '    ' + ($json -replace '^\{', "{`n      " -replace '","', "`",`n      `"" -replace '\}$', "`n    }")
$block = $block -replace '":"', '": "'
$existing = @($catalog.vendor | Where-Object { $_.pn -eq $Pn })
if ($existing.Count -gt 1) { throw "The catalog has more than one $Pn." }
$lines = $text -split "`n"
if ($existing.Count -eq 1) {
    $start = 0
    while ($lines[$start] -notmatch ('^\s+"pn": "' + [regex]::Escape($Pn) + '",?$')) { $start++ }
    while ($lines[$start].Trim() -ne '{') { $start-- }
    $end = $start
    while ($lines[$end] -notmatch '^\s+\},?$') { $end++ }
    $comma = if ($lines[$end].Trim().EndsWith(',')) { ',' } else { '' }
    $lines = @($lines[0..($start - 1)]) + @(($block + $comma) -split "`n") + @($lines[($end + 1)..($lines.Count - 1)])
    $action = 'Updated'
} else {
    $close = 0
    while ($close -lt $lines.Count -and $lines[$close] -ne '  ],') { $close++ }
    if ($close -ge $lines.Count -or $lines[$close - 1] -notmatch '^\s+\}$') { throw 'Could not find the end of the vendor list.' }
    $lines[$close - 1] = $lines[$close - 1] + ','
    $lines = @($lines[0..($close - 1)]) + @($block -split "`n") + @($lines[$close..($lines.Count - 1)])
    $action = 'Added'
}
$out = ($lines -join "`n")
$null = $out | ConvertFrom-Json
[IO.File]::WriteAllText($catalogPath, $out, (New-Object Text.UTF8Encoding $false))
Write-Output "$action $Vendor $Pn ($sha)."
