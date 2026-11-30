# Installs the pinned Inno Setup compiler (ADDIN_INNO_VERSION) for the current user and prints ISCC.exe's path.
# Checks the download against ADDIN_INNO_SHA256 first. Used by CI. Safe to run again.
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null

$version = Get-PdmConfig ADDIN_INNO_VERSION
$dir = Join-Path $env:LOCALAPPDATA "Programs\Inno Setup $($version.Split('.')[0])"
$iscc = Join-Path $dir 'ISCC.exe'
if (-not ((Test-Path $iscc) -and ((& $iscc --version) -join ' ') -match [regex]::Escape($version))) {
    $tag = 'is-' + $version.Replace('.', '_')
    $file = Join-Path $env:TEMP "innosetup-$version-x64.exe"
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/jrsoftware/issrc/releases/download/$tag/innosetup-$version-x64.exe" -OutFile $file
    if ((Get-FileHash -Algorithm SHA256 $file).Hash -ne (Get-PdmConfig ADDIN_INNO_SHA256)) { throw 'The Inno Setup download does not match ADDIN_INNO_SHA256.' }
    $p = Start-Process -FilePath $file -ArgumentList @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART', '/CURRENTUSER', "/DIR=`"$dir`"") -Wait -PassThru
    if ($p.ExitCode -ne 0 -or -not (Test-Path $iscc)) { throw "Inno Setup install failed ($($p.ExitCode))." }
}
$iscc
