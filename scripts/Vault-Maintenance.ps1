$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null
$repoRoot = Split-Path -Parent $PSScriptRoot
$pdm = Join-Path $repoRoot 'addin/out/g11/pdm.exe'
$repo = Get-PdmConfig VAULT_REPO
$branch = Get-PdmConfig VAULT_BRANCH
$remote = (Get-PdmConfig GITEA_URL).TrimEnd('/') + '/' + (Get-PdmConfig GITEA_ORG) + "/$repo.git"
$portal = (Get-PdmConfig PORTAL_URL).TrimEnd('/') + '/api'
$maintenanceProfile = 'library-admin'
$work = Join-Path (Expand-PdmPath (Get-PdmConfig ADDIN_INSTALL_DIR)) 'library-work'
$vault = Join-Path $work 'vault'

function Invoke-Pdm {
    & $pdm --profile $maintenanceProfile --vault $vault @args
    if ($LASTEXITCODE) { throw "pdm.exe $($args[0]) failed ($LASTEXITCODE)." }
}

function Invoke-VaultGit {
    & git -C $vault @args
    if ($LASTEXITCODE) { throw "git $($args[0]) failed ($LASTEXITCODE)." }
}

function Invoke-Portal([string]$path, [string]$method = 'Get', $data = $null) {
    # A fresh connection each time. Reused ones get closed by Cloudflare and fail at random.
    $params = @{ Uri = "$portal/$path"; Method = $method; Headers = $portalHeaders; DisableKeepAlive = $true }
    if ($null -ne $data) {
        $params.ContentType = 'application/json'
        $params.Body = ConvertTo-Json -InputObject $data -Compress
    }
    $result = Invoke-RestMethod @params
    foreach ($item in $result) { $item }
}

function Open-MaintenanceVault {
    if (!(Test-Path -LiteralPath $pdm)) { throw 'Build with addin/Build-Addin.ps1 -OutDir out/g11 first.' }
    $script:portalHeaders = @{ Authorization = 'Bearer ' + (Get-PdmSecret GITEA_ADMIN_TOKEN) }
    if (!(Invoke-Portal 'me').admin) { throw 'Sign in as a vault admin first.' }
    & $pdm --profile $maintenanceProfile whoami | Out-Null
    if ($LASTEXITCODE -eq 3) {
        Get-PdmSecret GITEA_ADMIN_TOKEN | & $pdm --profile $maintenanceProfile login --token-stdin | Out-Host
    }
    if ($LASTEXITCODE) { throw 'Could not sign in to the maintenance clone.' }
    if (!(Test-Path -LiteralPath (Join-Path $vault '.git'))) {
        Invoke-Pdm setup --folders (Get-PdmConfig LIBRARY_FOLDER) | Out-Host
    }
    if ((Invoke-VaultGit config remote.origin.url) -cne $remote -or (Invoke-VaultGit branch --show-current) -cne $branch) {
        throw 'The maintenance clone points to a different vault or branch.'
    }
    Invoke-Pdm get | Out-Host
    if (Invoke-VaultGit status --porcelain) { throw 'The maintenance clone has local changes. Review them before continuing.' }
}
