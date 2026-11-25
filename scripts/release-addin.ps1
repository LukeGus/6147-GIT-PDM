param(
    [string]$Version,
    [string]$InnoCompiler,
    [string]$UpdateCaCertificate,
    [switch]$PackageOnly,
    [switch]$PublishOnly,
    [switch]$StudentOnly
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null
if (-not $Version) { $Version = Get-PdmConfig ADDIN_VERSION }
if ($Version -notmatch '^(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$') { throw 'Use a version like 0.9.0.' }
$parts = @($Version.Split('.') | ForEach-Object { [int]$_ })
if ($parts[0] -gt 255 -or $parts[1] -gt 255 -or $parts[2] -gt 65535) { throw 'The version does not fit in the machine MSI.' }
if ($StudentOnly -and -not $PackageOnly) { throw 'Use -StudentOnly with -PackageOnly.' }
if ($PackageOnly -and $PublishOnly) { throw 'Choose one of -PackageOnly or -PublishOnly.' }

$out = Join-Path $root "addin\out\g9-package-$Version"
$installer = Join-Path $root 'addin\Installer'
$git = Get-Command git.exe -ErrorAction Stop
$gitDir = Split-Path -Parent (Split-Path -Parent $git.Source)
$bash = Join-Path $gitDir 'bin\bash.exe'
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'

Push-Location $root
try {
    if (-not $UpdateCaCertificate) {
        $pem = (& $bash scripts/publish-addin.sh --ca) -join [Environment]::NewLine
        if ($LASTEXITCODE -ne 0) { throw 'Could not get the update CA from the container.' }
    } else {
        $pem = [IO.File]::ReadAllText((Resolve-Path -LiteralPath $UpdateCaCertificate).Path)
        if ($pem -notmatch '-----BEGIN CERTIFICATE-----') {
            $encoded = [Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $UpdateCaCertificate).Path), 'InsertLineBreaks')
            $pem = "-----BEGIN CERTIFICATE-----`n$encoded`n-----END CERTIFICATE-----`n"
        }
    }
    if (-not $PublishOnly) {
        $base64 = $pem -replace '-----BEGIN CERTIFICATE-----|-----END CERTIFICATE-----|\s', ''
        $der = [Convert]::FromBase64String($base64)
        $certificate = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2 -ArgumentList (,$der)
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $pin = [BitConverter]::ToString($sha.ComputeHash($certificate.RawData)).Replace('-', '') }
        finally { $sha.Dispose(); $certificate.Dispose() }

        if (-not $InnoCompiler) {
            $inno = Get-Command ISCC.exe -ErrorAction SilentlyContinue
            if ($inno) { $InnoCompiler = $inno.Source }
            else { $InnoCompiler = Join-Path $env:LOCALAPPDATA 'Programs\Inno Setup 7\ISCC.exe' }
        }
        if (-not (Test-Path -LiteralPath $InnoCompiler)) { throw 'Install the pinned Inno Setup compiler or pass -InnoCompiler.' }
        $innoVersion = (& $InnoCompiler --version) -join ' '
        $expectedInno = Get-PdmConfig ADDIN_INNO_VERSION
        if ($LASTEXITCODE -ne 0 -or $innoVersion -notmatch ('(?<![\d.])' + [regex]::Escape($expectedInno) + '(?![\d.])')) {
            throw "Use Inno Setup $expectedInno."
        }

        $installName = (Get-PdmConfig ADDIN_INSTALL_DIR) -replace '^%LOCALAPPDATA%\\', ''
        if ($installName -notmatch '^[A-Za-z0-9][A-Za-z0-9 ._-]*$') { throw 'Use one 6147 PDM install folder under LOCALAPPDATA.' }
        $relativeStage = "out\g9-stage-$Version"
        $stage = Join-Path $root "addin\$relativeStage"
        & (Join-Path $root 'addin\Build-Addin.ps1') -OutDir $relativeStage -BuildVersion $Version -UpdateCaSha256 $pin -UpdateCaDer $der
        Push-Location (Join-Path $root 'addin')
        try {
            & $dotnet test --project Pdm.Tests/Pdm.Tests.csproj --configuration Release --no-build -- --filter-not-trait 'Category=Integration'
            if ($LASTEXITCODE -ne 0) { throw 'Add-in unit checks failed.' }
        } finally { Pop-Location }

        $source = Get-Content -Raw -LiteralPath (Join-Path $root 'addin\Pdm.AddIn\PdmAddin.cs')
        $clsid = [regex]::Match($source, 'Guid\("([0-9A-Fa-f-]{36})"\)').Groups[1].Value
        $progId = [regex]::Match($source, 'ProgId\("([^"]+)"\)').Groups[1].Value
        if (-not $clsid -or -not $progId) { throw 'Could not read the add-in registration.' }
        $assembly = [Reflection.AssemblyName]::GetAssemblyName((Join-Path $stage 'Frc6147.Pdm.AddIn.dll'))
        New-Item -ItemType Directory -Force -Path $out | Out-Null
        $innoArgs = @(
            "--no-signing", "--quiet", "/DStageDir=$stage", "/DPackageDir=$out", "/DInstallName=$installName",
            "/DComId=$clsid", "/DProgId=$progId", "/DClassName=Frc6147.Pdm.AddIn.PdmAddin",
            "/DAssemblyVersion=$($assembly.Version)", "/DAssemblyName=$($assembly.FullName)",
            "/DVersion=$Version", "/DVersionMajor=$($parts[0])", "/DVersionMinor=$($parts[1])", "/DVersionPatch=$($parts[2])",
            "/DSwYear=$(Get-PdmConfig SW_YEAR)", "/DSwMajor=$(Get-PdmConfig SW_MAJOR)", (Join-Path $installer 'Setup.iss')
        )
        & $InnoCompiler @innoArgs
        if ($LASTEXITCODE -ne 0) { throw 'Student installer build failed.' }

        if (-not $StudentOnly) {
            $wixVersion = Get-PdmConfig ADDIN_WIX_VERSION
            $wixDir = Join-Path $root "addin\out\wix-$wixVersion"
            $wix = Join-Path $wixDir 'wix.exe'
            if (-not (Test-Path $wix)) {
                & $dotnet tool install wix --version $wixVersion --tool-path $wixDir
                if ($LASTEXITCODE -ne 0) { throw 'WiX tool install failed.' }
            }
            $msi = Join-Path $out "6147-PDM-$Version-Machine.msi"
            & $wix build -arch x64 -d "ComId={$clsid}" -d "Version=$Version" -o $msi (Join-Path $installer 'Machine.wxs')
            if ($LASTEXITCODE -ne 0) { throw "Machine MSI build failed. On first use, review the WiX terms and run: & '$wix' eula accept wix7" }
            $userMsi = Join-Path $out "6147-PDM-$Version.msi"
            $wixArgs = @('build', '-arch', 'x64',
                '-d', "ComId={$clsid}", '-d', "Version=$Version", '-d', "StageDir=$stage",
                '-d', "InstallName=$installName", '-d', "ProgId=$progId", '-d', "AssemblyName=$($assembly.FullName)",
                '-d', "AssemblyVersion=$($assembly.Version)",
                '-o', $userMsi, (Join-Path $installer 'User.wxs'))
            & $wix @wixArgs
            if ($LASTEXITCODE -ne 0) { throw 'User MSI build failed.' }
        }
    }

    if (-not $PackageOnly) {
        & $bash scripts/publish-addin.sh $Version "addin/out/g9-package-$Version"
        if ($LASTEXITCODE -ne 0) { throw 'Add-in publish failed.' }
        $ca = [IO.Path]::GetTempFileName()
        try {
            [IO.File]::WriteAllText($ca, $pem)
            $json = & curl.exe --proto '=https' --ssl-revoke-best-effort --cacert $ca -fsS ((Get-PdmConfig ADDIN_UPDATE_URL) + 'latest.json')
            if ($LASTEXITCODE -ne 0) { throw 'Could not read the published HTTPS feed.' }
            $manifest = $json | ConvertFrom-Json
        } finally { Remove-Item -LiteralPath $ca }
        $expected = "6147-PDM-$Version.msi"
        $digest = (Get-FileHash -Algorithm SHA256 (Join-Path $out $expected)).Hash
        if ($manifest.version -ne $Version -or $manifest.msi -ne $expected -or $manifest.msiSha256 -ne $digest) {
            throw 'The live update feed did not match this release.'
        }
    }
    Write-PdmLog "6147 PDM $Version installers are in $out"
} finally { Pop-Location }
