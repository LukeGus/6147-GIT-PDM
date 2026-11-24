param([Parameter(Mandatory)][string]$OutputDirectory, [string]$VerificationPdf)
$ErrorActionPreference = 'Stop'
Import-Module (Join-Path $PSScriptRoot 'Lib.psm1') -Force
Import-PdmConfig | Out-Null
$install = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$build = Join-Path (Split-Path -Parent $PSScriptRoot) 'addin/Pdm.AddIn/bin/Release/net48'
$refs = @('SolidWorks.Interop.sldworks.dll', 'SolidWorks.Interop.swconst.dll') |
    ForEach-Object { Join-Path $install "api/redist/$_" }
foreach ($dll in $refs) { [Reflection.Assembly]::LoadFrom($dll) | Out-Null }
$output = [IO.Path]::GetFullPath($OutputDirectory)
if ((Test-Path $output) -and (Get-ChildItem -LiteralPath $output -Force)) {
    throw 'Use an empty folder for the new templates.'
}
[IO.Directory]::CreateDirectory($output) | Out-Null

$source = Join-Path $install 'lang/english/sldmaterials/solidworks materials.sldmat'
$materials = New-Object System.Xml.XmlDocument
$materials.Load($source)
$library = New-Object System.Xml.XmlDocument
$library.AppendChild($library.ImportNode($materials.DocumentElement, $false)) | Out-Null
$category = $library.CreateElement('classification')
$category.SetAttribute('name', '6147 Team Materials')
$library.DocumentElement.AppendChild($category) | Out-Null
$names = [ordered]@{
    '6061-T6' = '6061-T6 (SS)'
    '7075-T6' = '7075-T6, Plate (SS)'
    'Polycarbonate' = 'PC High Viscosity'
    'HDPE' = 'PE High Density'
    'Nylon' = 'Nylon 101'
}
foreach ($name in $names.Keys) {
    $entry = $materials.SelectSingleNode("//material[@name='$($names[$name])']")
    if (!$entry) { throw "SOLIDWORKS material missing: $($names[$name])" }
    $material = $library.ImportNode($entry, $true)
    $material.SetAttribute('name', $name)
    $material.SetAttribute('propertysource', "SOLIDWORKS 2026: $($names[$name])")
    $category.AppendChild($material) | Out-Null
}
$id = 9001
foreach ($filament in @(@('PLA', '1240'), @('PETG', '1270'))) {
    $material = $library.CreateElement('material')
    $material.SetAttribute('name', $filament[0])
    $material.SetAttribute('matid', [string]$id++)
    $material.SetAttribute('envdata', '0')
    $material.SetAttribute('description', 'Typical filament density for mass estimates.')
    $material.SetAttribute('propertysource', 'Prusament filament technical data sheet')
    $physical = $library.CreateElement('physicalproperties')
    $density = $library.CreateElement('DENS')
    $density.SetAttribute('displayname', 'Mass density')
    $density.SetAttribute('value', $filament[1])
    $physical.AppendChild($density) | Out-Null
    $material.AppendChild($physical) | Out-Null
    $category.AppendChild($material) | Out-Null
}
$library.Save((Join-Path $output '6147 Materials.sldmat'))

Add-Type -ReferencedAssemblies $refs -Path (Join-Path $PSScriptRoot 'CadTemplateBuilder.cs')
$addin = [Reflection.Assembly]::LoadFrom((Join-Path $build 'Frc6147.Pdm.AddIn.dll'))
$exe = [IO.Path]::Combine($install, 'SLDWORKS.exe')
$pdf = if ($VerificationPdf) { [IO.Path]::GetFullPath($VerificationPdf) } else { '' }
[CadTemplateBuilder]::Run($addin, $exe, $output, (Join-Path $install 'lang/english/bom-standard.sldbomtbt'), $pdf)
foreach ($file in Get-ChildItem -LiteralPath $output -File) {
    $name = $file.BaseName + $file.Extension.ToLowerInvariant()
    if ($file.Name -cne $name) {
        $temporary = $file.Name + '.tmp'
        Rename-Item -LiteralPath $file.FullName -NewName $temporary
        Rename-Item -LiteralPath (Join-Path $output $temporary) -NewName $name
    }
}
Write-Output "Template files saved in $output"
