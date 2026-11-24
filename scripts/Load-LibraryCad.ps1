$swPath = Expand-PdmPath (Get-PdmConfig SW_INSTALL_DIR)
$interop = @('SolidWorks.Interop.sldworks.dll', 'SolidWorks.Interop.swconst.dll') |
    ForEach-Object { Join-Path $swPath "api/redist/$_" }
foreach ($dll in $interop) { [Reflection.Assembly]::LoadFrom($dll) | Out-Null }
if (!('LibraryCad' -as [type])) {
    Add-Type -ReferencedAssemblies $interop -Path (Join-Path $PSScriptRoot 'LibraryCad.cs')
}
function New-LibraryCad {
    New-Object LibraryCad (Join-Path (Split-Path -Parent $pdm) 'Frc6147.Pdm.AddIn.dll'), (Join-Path $swPath 'SLDWORKS.exe')
}
