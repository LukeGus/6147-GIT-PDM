# Downloads MinGit and git-lfs for the add-in, checks their SHA256 against config, unpacks them.
# Result: addin\tools\cache\mingit-<ver>\cmd\git.exe and addin\tools\cache\git-lfs-<ver>\git-lfs.exe
# Safe to run again: it skips what is already there and checked.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Import-Module (Join-Path $root 'scripts\Lib.psm1') -Force
Import-PdmConfig | Out-Null

$cache = Join-Path $PSScriptRoot 'cache'
New-Item -ItemType Directory -Force -Path $cache | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-Checked([string]$Url, [string]$File, [string]$Sha) {
    $path = Join-Path $cache $File
    if (Test-Path $path) {
        if ((Get-FileHash -Algorithm SHA256 $path).Hash -eq $Sha.ToUpper()) { return $path }
        Remove-Item -Force $path
    }
    Write-PdmLog "Downloading $File"
    $tmp = "$path.part"
    Invoke-WebRequest -UseBasicParsing -Uri $Url -OutFile $tmp
    $got = (Get-FileHash -Algorithm SHA256 $tmp).Hash
    if ($got -ne $Sha.ToUpper()) {
        Remove-Item -Force $tmp
        throw "SHA256 of $File does not match config. Got $got."
    }
    Move-Item -Force $tmp $path
    $path
}

function Expand-Once([string]$Zip, [string]$Dest, [string]$Marker) {
    if (Test-Path (Join-Path $Dest $Marker)) { return }
    if (Test-Path $Dest) { Remove-Item -Recurse -Force $Dest }
    Expand-Archive -Path $Zip -DestinationPath $Dest
}

$gitVer = Get-PdmConfig MINGIT_VERSION
$gitZip = Get-Checked "https://github.com/git-for-windows/git/releases/download/v$gitVer.windows.1/MinGit-$gitVer-64-bit.zip" `
    "MinGit-$gitVer-64-bit.zip" (Get-PdmConfig MINGIT_SHA256)
$gitDir = Join-Path $cache "mingit-$gitVer"
Expand-Once $gitZip $gitDir 'cmd\git.exe'

$lfsVer = Get-PdmConfig GIT_LFS_VERSION
$lfsZip = Get-Checked "https://github.com/git-lfs/git-lfs/releases/download/v$lfsVer/git-lfs-windows-amd64-v$lfsVer.zip" `
    "git-lfs-windows-amd64-v$lfsVer.zip" (Get-PdmConfig GIT_LFS_SHA256)
$lfsDir = Join-Path $cache "git-lfs-$lfsVer"
if (-not (Test-Path (Join-Path $lfsDir 'git-lfs.exe'))) {
    $tmp = Join-Path $cache "git-lfs-$lfsVer-unpack"
    if (Test-Path $tmp) { Remove-Item -Recurse -Force $tmp }
    Expand-Archive -Path $lfsZip -DestinationPath $tmp
    $exe = Get-ChildItem -Recurse -Path $tmp -Filter 'git-lfs.exe' | Select-Object -First 1
    if (-not $exe) { throw 'git-lfs.exe not found in the zip' }
    New-Item -ItemType Directory -Force -Path $lfsDir | Out-Null
    Copy-Item -Force $exe.FullName $lfsDir
    Get-ChildItem -Path $exe.DirectoryName -Filter '*.md' | Copy-Item -Destination $lfsDir
    Remove-Item -Recurse -Force $tmp
}

$v1 = & (Join-Path $gitDir 'cmd\git.exe') --version
$v2 = & (Join-Path $lfsDir 'git-lfs.exe') version
Write-PdmLog "$v1; $v2"
