# The CAD code lives in the add-in (Pdm.AddIn/Cad/LibraryCad.cs), so scripts and the Add a part button match.
$swPath = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
[Reflection.Assembly]::LoadFrom((Join-Path (Split-Path -Parent $pdm) 'Frc6147.Pdm.AddIn.dll')) | Out-Null
function New-LibraryCad {
    [Frc6147.Pdm.AddIn.LibraryCad]::Start((Join-Path $swPath 'SLDWORKS.exe'))
}
