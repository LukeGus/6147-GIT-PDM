# Shared helpers for 6147 PDM PowerShell scripts. Works on Windows PowerShell 5.1 and PowerShell 7.
# Use with: Import-Module "$PSScriptRoot\Lib.psm1" -Force
# Config: config\hera.env, or the file in $env:PDM_CONFIG.
# Secrets: read by name from the secrets file, never printed or logged.

Set-StrictMode -Version 3.0

$script:PdmRoot = Split-Path -Parent $PSScriptRoot
$script:ExampleConfig = Join-Path $script:PdmRoot 'config\example.env'
$script:IntKeys = @('TEAM_NUMBER', 'SEASON', 'CT_ID', 'CT_CIDR', 'CT_CORES', 'CT_MEMORY_MB', 'CT_SWAP_MB',
    'CT_DISK_GB', 'CT_DISK_GB_LATER', 'CT_UNPRIVILEGED', 'CT_NESTING', 'CT_ONBOOT', 'SSH_PORT', 'CADDY_ADMIN_PORT',
    'GITEA_PUBLIC_PORT', 'GITEA_INTERNAL_PORT', 'PORTAL_PUBLIC_PORT', 'PORTAL_INTERNAL_PORT', 'POSTGRES_PORT',
    'ADDIN_UPDATE_PORT', 'SW_MAJOR', 'SW_YEAR',
    'POSTGRES_MAJOR', 'LFS_TEST_SIZE_MB', 'ADDIN_LOG_KEEP_DAYS', 'LFS_CONCURRENT_TRANSFERS', 'LFS_PRUNE_DAYS', 'PG_SHARED_BUFFERS_MB', 'PG_EFFECTIVE_CACHE_MB', 'PG_WORK_MEM_MB',
    'PG_MAINT_WORK_MEM_MB', 'PG_MAX_CONNECTIONS', 'PORTAL_LOCK_POLL_SECONDS', 'PORTAL_MAX_PREVIEW_MB',
    'PORTAL_MAX_SHOP_FILE_MB', 'PORTAL_MAX_CHECKIN_MB', 'PORTAL_TEST_TUNNEL_PORT', 'REBUILD_CT_ID')
$script:IpKeys = @('CT_IP', 'CT_GATEWAY', 'REBUILD_CT_IP')
$script:UrlKeys = @('GITEA_URL', 'PORTAL_URL', 'ADDIN_UPDATE_URL')

function Get-PdmRoot { $script:PdmRoot }

function Write-PdmLog {
    param([Parameter(Mandatory)][string]$Message)
    Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $Message)
}

# Reads a KEY=value file into an ordered dictionary. Plain lines only, no code.
function Read-PdmEnvFile {
    param([Parameter(Mandatory)][string]$Path)
    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) { throw "File not found: $Path" }
    $result = [ordered]@{}
    $n = 0
    foreach ($line in [IO.File]::ReadAllLines($Path)) {
        $n++
        if ($line -match '^\s*(#|$)') { continue }
        if ($line -notmatch '^([A-Z][A-Z0-9_]*)=(.*)$') { throw "$Path line $n is not KEY=value" }
        $key = $Matches[1]
        $val = $Matches[2].Trim()
        if ($val -match '^"(.*)"$' -or $val -match "^'(.*)'$") { $val = $Matches[1] }
        $result[$key] = $val
    }
    $result
}

# Loads the config. Returns an ordered dictionary and keeps it for Get-PdmConfig.
function Import-PdmConfig {
    param([string]$Path)
    if (-not $Path) { $Path = $env:PDM_CONFIG }
    if (-not $Path) { $Path = Join-Path $script:PdmRoot 'config\hera.env' }
    $script:Config = Read-PdmEnvFile -Path $Path
    $script:ConfigPath = (Resolve-Path -LiteralPath $Path).Path
    $script:Config
}

function Get-PdmConfig {
    param([Parameter(Mandatory)][string]$Key)
    if (-not (Test-Path variable:script:Config)) { Import-PdmConfig | Out-Null }
    $val = $script:Config[$Key]
    if ([string]::IsNullOrEmpty($val)) { throw "Missing in config: $Key" }
    $val
}

function Test-PdmIpv4 {
    param([string]$Ip)
    if ($Ip -notmatch '^(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})$') { return $false }
    foreach ($i in 1..4) { if ([int]$Matches[$i] -gt 255) { return $false } }
    $true
}

function Test-PdmIpInSubnet {
    param([string]$Ip, [string]$Subnet)
    $parts = $Subnet -split '/'
    if ($parts.Count -ne 2 -or -not (Test-PdmIpv4 $Ip) -or -not (Test-PdmIpv4 $parts[0])) { return $false }
    $bits = 0
    if (-not [int]::TryParse($parts[1], [ref]$bits) -or $bits -gt 32) { return $false }
    $all = [uint64]4294967295
    $toInt = { param($a) $b = ([Net.IPAddress]::Parse($a)).GetAddressBytes(); ([uint64]$b[0] -shl 24) -bor ([uint64]$b[1] -shl 16) -bor ([uint64]$b[2] -shl 8) -bor [uint64]$b[3] }
    $mask = ($all -shl (32 - $bits)) -band $all
    ((& $toInt $Ip) -band $mask) -eq ((& $toInt $parts[0]) -band $mask)
}

# Checks the loaded config. Writes OK or FAIL per check, returns the number of FAILs.
function Assert-PdmConfig {
    if (-not (Test-Path variable:script:Config)) { Import-PdmConfig | Out-Null }
    $c = $script:Config
    $fails = 0
    $ok = { param($m) Write-Host "OK    $m" }

    $exKeys = @((Read-PdmEnvFile -Path $script:ExampleConfig).Keys)
    $missing = @($exKeys | Where-Object { -not $c.Contains($_) -or [string]::IsNullOrEmpty($c[$_]) })
    if ($missing.Count -eq 0) { & $ok 'all keys from example.env are set' } else { Write-Host "FAIL  missing or empty: $($missing -join ' ')"; $fails++ }

    $extra = @($c.Keys | Where-Object { $exKeys -notcontains $_ })
    if ($extra.Count -eq 0) { & $ok 'no keys missing from example.env' } else { Write-Host "FAIL  add to example.env: $($extra -join ' ')"; $fails++ }

    $bad = @($script:IntKeys | Where-Object { "$($c[$_])" -notmatch '^\d+$' })
    if ($bad.Count -eq 0) { & $ok 'number values are whole numbers' } else { Write-Host "FAIL  must be whole numbers: $($bad -join ' ')"; $fails++ }

    $bad = @($script:IpKeys | Where-Object { -not (Test-PdmIpv4 "$($c[$_])") })
    if ($bad.Count -eq 0) { & $ok 'IP values are valid' } else { Write-Host "FAIL  not IPv4 addresses: $($bad -join ' ')"; $fails++ }

    if ((Test-PdmIpInSubnet "$($c['CT_IP'])" "$($c['CT_SUBNET'])") -and (Test-PdmIpInSubnet "$($c['CT_GATEWAY'])" "$($c['CT_SUBNET'])")) {
        & $ok 'CT_IP and CT_GATEWAY are inside CT_SUBNET'
    } else { Write-Host 'FAIL  CT_IP or CT_GATEWAY is outside CT_SUBNET'; $fails++ }

    $bad = @($script:UrlKeys | Where-Object { "$($c[$_])" -notmatch '^https?://.+/$' })
    if ($bad.Count -eq 0) { & $ok 'URL values are valid' } else { Write-Host "FAIL  URLs must start with http:// or https:// and end with /: $($bad -join ' ')"; $fails++ }

    $protected = "$($c['PVE_PROTECTED_VMIDS'])" -split '\s+'
    if ($protected -contains "$($c['CT_ID'])") { Write-Host "FAIL  CT_ID $($c['CT_ID']) is in PVE_PROTECTED_VMIDS"; $fails++ } else { & $ok 'CT_ID is not a protected id' }

    if ("$($c['SEASON'])" -match '^20\d{2}$') { & $ok 'SEASON looks like a year' } else { Write-Host 'FAIL  SEASON must be a year like 2027'; $fails++ }
    $fails
}

# Expands %VARS% and ~ in a config path.
function Expand-PdmPath {
    param([Parameter(Mandatory)][string]$Path)
    $p = [Environment]::ExpandEnvironmentVariables($Path)
    if ($p.StartsWith('~')) { $p = $env:USERPROFILE + $p.Substring(1) }
    $p
}

function Get-PdmSecretNames {
    @([IO.File]::ReadAllLines((Join-Path $script:PdmRoot 'config\secret-names.txt')) |
        ForEach-Object { $_.Trim() } | Where-Object { $_ -and -not $_.StartsWith('#') })
}

function Get-PdmSecretsFile {
    if ($env:PDM_SECRETS_FILE) { return Expand-PdmPath $env:PDM_SECRETS_FILE }
    $raw = $null
    if (Test-Path variable:script:Config) { $raw = $script:Config['SECRETS_FILE'] }
    if (-not $raw) { $raw = '%USERPROFILE%\.6147-pdm\secrets.env' }
    Expand-PdmPath $raw
}

# True if the secrets file has a line for Name (value may be empty). Never prints the value.
function Test-PdmSecretDefined {
    param([Parameter(Mandatory)][string]$Name)
    $file = Get-PdmSecretsFile
    if (-not (Test-Path -LiteralPath $file)) { return $false }
    [bool](@([IO.File]::ReadAllLines($file)) | Where-Object { $_.StartsWith("$Name=") })
}

# Returns the value of secret Name. Throws if missing or empty. Do not print the result.
function Get-PdmSecret {
    param([Parameter(Mandatory)][string]$Name)
    $file = Get-PdmSecretsFile
    if (-not (Test-Path -LiteralPath $file)) { throw "Secrets file not found: $file" }
    foreach ($line in [IO.File]::ReadAllLines($file)) {
        if ($line.StartsWith("$Name=")) {
            $val = $line.Substring($Name.Length + 1)
            if ($val) { return $val }
        }
    }
    throw "Secret $Name is empty or missing in $file"
}

# Sets secret Name in the secrets file, adding the line if needed. Keeps all other lines.
function Set-PdmSecret {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][AllowEmptyString()][string]$Value)
    if ($Name -notmatch '^[A-Z][A-Z0-9_]*$') { throw "Bad secret name: $Name" }
    if ($Value -match '[\r\n]') { throw "Secret $Name cannot contain a line break" }
    $file = Get-PdmSecretsFile
    $dir = Split-Path -Parent $file
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $lines = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $file) { $lines.AddRange([string[]][IO.File]::ReadAllLines($file)) }
    $found = $false
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i].StartsWith("$Name=")) { $lines[$i] = "$Name=$Value"; $found = $true; break }
    }
    if (-not $found) { $lines.Add("$Name=$Value") }
    [IO.File]::WriteAllText($file, (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding($false)))
}

# Adds empty lines for the given names if they are missing. Never changes existing lines.
function Add-PdmSecretNames {
    param([Parameter(Mandatory)][string[]]$Names, [string]$Heading)
    $file = Get-PdmSecretsFile
    $dir = Split-Path -Parent $file
    if (-not (Test-Path -LiteralPath $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $lines = New-Object System.Collections.Generic.List[string]
    if (Test-Path -LiteralPath $file) {
        $lines.AddRange([string[]][IO.File]::ReadAllLines($file))
    } else {
        $lines.Add('# 6147 PDM secrets. Never commit, paste or log this file.')
        $lines.Add('# One NAME=value per line. Copy new values into your password manager too.')
    }
    $missing = @($Names | Where-Object { $n = $_; -not ($lines | Where-Object { $_.StartsWith("$n=") }) })
    if ($missing.Count -eq 0) { return 0 }
    if ($Heading -and -not ($lines -contains "# $Heading")) { $lines.Add(''); $lines.Add("# $Heading") }
    foreach ($n in $missing) { $lines.Add("$n=") }
    [IO.File]::WriteAllText($file, (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding($false)))
    $missing.Count
}

Export-ModuleMember -Function Get-PdmRoot, Write-PdmLog, Read-PdmEnvFile, Import-PdmConfig, Get-PdmConfig,
    Test-PdmIpv4, Test-PdmIpInSubnet, Assert-PdmConfig, Expand-PdmPath, Get-PdmSecretNames, Get-PdmSecretsFile,
    Test-PdmSecretDefined, Get-PdmSecret, Set-PdmSecret, Add-PdmSecretNames
