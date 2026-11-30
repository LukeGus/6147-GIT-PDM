param(
    [string]$Version,
    [string]$InnoCompiler,
    [switch]$PackageOnly,
    [switch]$PublishOnly,
    [switch]$StudentOnly,
    # A staged build to package as is, for example one CI already signed. Skips the build and tests.
    [string]$Stage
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
# git.exe is in cmd\ or mingw64\bin\ depending on the shell, so look upward for Git's bin\bash.exe.
$bash = $null
$dir = Split-Path -Parent $git.Source
while ($dir -and -not $bash) {
    if (Test-Path (Join-Path $dir 'bin\bash.exe')) { $bash = Join-Path $dir 'bin\bash.exe' }
    $dir = Split-Path -Parent $dir
}
if (-not $bash) { throw 'Could not find Git Bash (bin\bash.exe) next to git.exe.' }
$dotnet = Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet\dotnet.exe'

Push-Location $root
try {
    # The feed has a public certificate, so the add-in uses normal Windows HTTPS trust (no pinned CA).
    if (-not $PublishOnly) {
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
        if ($Stage) {
            $stage = (Resolve-Path -LiteralPath $Stage).Path
            if (-not (Test-Path (Join-Path $stage 'Frc6147.Pdm.AddIn.dll'))) { throw "No add-in build in $stage." }
        } else {
            $relativeStage = "out\g9-stage-$Version"
            $stage = Join-Path $root "addin\$relativeStage"
            & (Join-Path $root 'addin\Build-Addin.ps1') -OutDir $relativeStage -BuildVersion $Version -Released
            Push-Location (Join-Path $root 'addin')
            try {
                & $dotnet test --project Pdm.Tests/Pdm.Tests.csproj --configuration Release --no-build -- --filter-not-trait 'Category=Integration'
                if ($LASTEXITCODE -ne 0) { throw 'Add-in unit checks failed.' }
            } finally { Pop-Location }
        }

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
        $json = & curl.exe --proto '=https' --ssl-revoke-best-effort -fsS ((Get-PdmConfig ADDIN_UPDATE_URL) + 'latest.json')
        if ($LASTEXITCODE -ne 0) { throw 'Could not read the published HTTPS feed.' }
        $manifest = $json | ConvertFrom-Json
        $expected = "6147-PDM-$Version.msi"
        $digest = (Get-FileHash -Algorithm SHA256 (Join-Path $out $expected)).Hash
        if ($manifest.version -ne $Version -or $manifest.msi -ne $expected -or $manifest.msiSha256 -ne $digest) {
            throw 'The live update feed did not match this release.'
        }
    }
    Write-PdmLog "6147 PDM $Version installers are in $out"
} finally { Pop-Location }
