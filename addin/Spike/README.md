# Spike (G1)

A small throwaway add-in that proved the add-in idea works in SOLIDWORKS 2026 Student Edition. It stays here as a reference for G7. Results: `docs/notes/spike-results.md`. API notes: `docs/notes/sw-api-facts.md`.

What it does: a "6147 Spike" task pane (WPF in `ElementHost`) with buttons to make test files, list references, save PNG and GLB copies, and read and write a custom property. It logs file events (open, before and after save, modify, close) and offers "Check out?" when you edit a read-only file. Log: `%TEMP%\6147Spike\spike.log`.

| File | What |
|---|---|
| `Spike.csproj` | net48, x64. Interop DLLs from `SW_INSTALL_DIR\api\redist` |
| `SpikeAddin.cs` | `ISwAddin`, task pane, button actions |
| `DocWatch.cs` | Per document events |
| `PaneHost.cs`, `SpikePane.cs` | WinForms host and WPF pane, with the keyboard fix |
| `Build-Spike.ps1` | Builds with the per user .NET SDK |
| `Register-Spike.ps1` | Installs and registers it, picking HKCU or HKLM |

## Build
```
powershell -File scripts\Install-DotnetSdk.ps1
powershell -File addin\Spike\Build-Spike.ps1
```

## Install (close SOLIDWORKS first)
In a normal PowerShell (no admin), copy the files and register the COM class for your user:
```
powershell -File addin\Spike\Register-Spike.ps1 -ComScope User -AddinScope User
```
SOLIDWORKS won't load it until the one admin key exists. In PowerShell "Run as administrator":
```
powershell -ExecutionPolicy Bypass -File "<repo>\addin\Spike\Register-Spike.ps1" -ComScope User -AddinScope Machine
```
After a rebuild, `-CopyOnly` just copies the new files (no admin).

## Remove
Run as administrator so the HKLM key goes too:
```
powershell -ExecutionPolicy Bypass -File "<repo>\addin\Spike\Register-Spike.ps1" -Unregister
```
