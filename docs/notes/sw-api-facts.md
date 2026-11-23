# SOLIDWORKS API facts (G1)

Checked on 2026-11-22 against SOLIDWORKS 2026 SP4.1 (`SLDWORKS.exe` 34.4.1.1011).

Where these come from:
- The API help that ships with SOLIDWORKS: `C:\Program Files\SOLIDWORKS Corp\SOLIDWORKS\api\sldworksapi.chm`, `sldworksapiprogguide.chm` and `swconst.chm`. This is the same text as help.solidworks.com, and it matches the installed version exactly.
- help.solidworks.com builds its pages with JavaScript, so scripts can't read them. The links below are the online copies for people to open.
- Online base: `https://help.solidworks.com/2026/english/api/sldworksapi/`. Page names look like `SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ISldWorks~CreateTaskpaneView3.htm`.

## Add-in basics
| Fact | Source |
|---|---|
| An add-in is a COM class that implements `ISwAddin` (`ConnectToSW(object ThisSW, int Cookie)`, `DisconnectFromSW()`), from `SolidWorks.Interop.swpublished`. | [Using SwAddin to Create a SOLIDWORKS Add-in](https://help.solidworks.com/2026/english/api/sldworksapiprogguide/OVERVIEW/Using_SwAddin_to_Create_a_SOLIDWORKS_Addin.htm) |
| The documented registration: the CLSID goes under `HKEY_LOCAL_MACHINE\SOFTWARE\SolidWorks\AddIns\{CLSID}` with Default (DWORD 1 = load at startup, 0 = not), `Description` and `Title`. C# add-ins are registered as COM classes with RegAsm. | same page |
| `HKEY_CURRENT_USER\Software\SolidWorks\AddInsStartup\{CLSID}` Default (DWORD 1 or 0) is the per user "load at startup" switch. Existing add-ins on this PC use it too. | same page, and the registry on this PC |
| On startup SOLIDWORKS reads the add-in list, creates each CLSID, asks for `ISwAddin`, and calls `ConnectToSW`. On exit, or when you untick the add-in, it calls `DisconnectFromSW`. | same page |
| .NET add-ins run in the SOLIDWORKS process on CLR 4 (`v4.0.30319`). The interop DLLs are built for CLR v4.0.30319. This PC has .NET Framework 4.8.1 (release 533509). Target .NET Framework 4.8, x64. | `ImageRuntimeVersion` of the interop DLL, and the spike log |

## Interop assemblies
- They're in `<install>\api\redist`: `SolidWorks.Interop.sldworks.dll`, `swconst.dll`, `swpublished.dll` and others, version 34.4.1.1011. `redist.txt` in the same folder says they may be shipped unchanged.
- They're not in the GAC on this PC. SOLIDWORKS loads its own copies from the install folder.
- Reference them with `EmbedInteropTypes=false`, because events need the real types.
- The interop has a type called `Environment`, so write `System.Environment` in full.
- `IModelDocExtension.SaveAs3` takes `ref int Errors, ref int Warnings` in the C# interop (the help says `out`).

## Task pane
| API | Notes | Source |
|---|---|---|
| `TaskpaneView ISldWorks.CreateTaskpaneView3(object ImageList, string ToolTip)` | `ImageList` is an array of PNG or BMP paths in 20, 32, 40, 64, 96 and 128 px. Gray (192, 192, 192) is transparent. Since 2017. | [CreateTaskpaneView3](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ISldWorks~CreateTaskpaneView3.htm) |
| `bool ITaskpaneView.DisplayWindowFromHandlex64(long WindowHandle)` | Shows any window by its handle. 64-bit SOLIDWORKS, early binding only. Since 2011. We pass a WinForms control holding WPF through `ElementHost`, so no second COM class needs registering. | [DisplayWindowFromHandlex64](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ITaskpaneView~DisplayWindowFromHandlex64.htm) |
| `ITaskpaneView.AddControl(ProgId, LicenseKey)` | The other way. It needs the control registered as its own COM class. Not used. | [AddControl](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ITaskpaneView~AddControl.htm) |

## References
| API | Notes | Source |
|---|---|---|
| `object ISldWorks.GetDocumentDependencies2(string Document, bool Traverseflag, bool Searchflag, bool AddReadOnlyInfo)` | Works on a file path, open or not. Returns a flat string array: name, full path, name, full path, and so on. `AddReadOnlyInfo` puts an extra `"Read-Only"` string after read-only files, which breaks the pairs, so we pass false and check the file ourselves. Suppressed components are included. | [GetDocumentDependencies2](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ISldWorks~GetDocumentDependencies2.htm) |
| `object IModelDocExtension.GetDependencies(bool Traverseflag, bool Searchflag, bool AddReadOnlyInfo, bool ListBrokenRefs, bool AppendImportedPaths)` | The same list from the open document in memory, and it can include broken references. | [GetDependencies](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.IModelDocExtension~GetDependencies.htm) |

## Custom properties
| API | Notes | Source |
|---|---|---|
| `int ICustomPropertyManager.Get6(string FieldName, bool UseCached, out string ValOut, out string ResolvedValOut, out bool WasResolved, out bool LinkToProperty)` | Returns `swCustomInfoGetResult_e`. Use `Extension.CustomPropertyManager[""]` for file level, or a configuration name. | [Get6](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ICustomPropertyManager~Get6.htm) |
| `int ICustomPropertyManager.Add3(string FieldName, int FieldType, string FieldValue, int OverwriteExisting)` | Use `swCustomInfoText` and `swCustomPropertyReplaceValue`. Returns `swCustomInfoAddResult_e`. Since 2014. | [Add3](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.ICustomPropertyManager~Add3.htm) |

## Save and export
| API | Notes | Source |
|---|---|---|
| `bool IModelDocExtension.SaveAs3(string Name, int Version, int Options, object ExportData, object AdvancedSaveAsOptions, ref int Errors, ref int Warnings)` | The file extension picks the format. `swSaveAsOptions_Silent \| swSaveAsOptions_Copy` saves a copy and leaves the open document on its own path. | [SaveAs3](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.IModelDocExtension~SaveAs3.htm) |
| `.png` | Saves an image of the current view. | tested in G1 |
| `.glb` | The API help has no page about glTF or Extended Reality export. Tested in G1: it works, and the exporter puts underscores in place of spaces in the file name. | tested in G1 |

## Events
| Event | Notes | Source |
|---|---|---|
| `SldWorks.FileOpenPostNotify(string FileName)` | Last event after a file opens. It's safe to change references, reload or close documents here. Since 2004 SP4. | [FileOpenPostNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DSldWorksEvents_FileOpenPostNotifyEventHandler.htm) |
| `SldWorks.ActiveModelDocChangeNotify()` | The active window switched to another document. | [ActiveModelDocChangeNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DSldWorksEvents_ActiveModelDocChangeNotifyEventHandler.htm) |
| `SldWorks.DocumentLoadNotify2(string docTitle, string docPath)` | Fires for each referenced document too, so expect many calls when an assembly opens. | [DocumentLoadNotify2](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DSldWorksEvents_DocumentLoadNotify2EventHandler.htm) |
| `SldWorks.FileCloseNotify(string FileName, int reason)` | Only fires after `ISldWorks.CloseAndReopen`. It isn't a general "file closed" event. | [FileCloseNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DSldWorksEvents_FileCloseNotifyEventHandler.htm) |
| `PartDoc / AssemblyDoc / DrawingDoc .FileSaveNotify(string FileName)` | Before save. A file that was never saved gets `FileSaveAsNotify2` instead. | [FileSaveNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DPartDocEvents_FileSaveNotifyEventHandler.htm) |
| `.FileSavePostNotify(int saveType, string FileName)` | After save. | [FileSavePostNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DPartDocEvents_FileSavePostNotifyEventHandler.htm) |
| `.ModifyNotify()` | The document became dirty. It fires again after each save, the next time something changes. | [ModifyNotify](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DPartDocEvents_ModifyNotifyEventHandler.htm) |
| `.DestroyNotify2(int DestroyType)` | The "file closed" event to use. `swDestroyNotifyDestroy` means gone from memory. `swDestroyNotifyHidden` means still loaded because a parent uses it. | [DestroyNotify2](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.DPartDocEvents_DestroyNotify2EventHandler.htm) |

## Read-only documents
| API | Notes | Source |
|---|---|---|
| `bool IModelDoc2.IsOpenedReadOnly()` | True when the document was opened read-only. | [IsOpenedReadOnly](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.IModelDoc2~IsOpenedReadOnly.htm) |
| `bool IModelDoc2.SetReadOnlyState(bool SetReadOnly)` | Setting it to false only changes the SOLIDWORKS state. It works only if the file could be opened for writing: the file must not be read-only on disk and nobody else may have it open for writing. So the order is: take the lock, make the file writable, then call `SetReadOnlyState(false)`. | [SetReadOnlyState](https://help.solidworks.com/2026/english/api/sldworksapi/SOLIDWORKS.Interop.sldworks~SOLIDWORKS.Interop.sldworks.IModelDoc2~SetReadOnlyState.htm) |

## COM registration per user (Microsoft Learn)
- Class registrations live in both `HKLM\Software\Classes` and `HKCU\Software\Classes`. `HKEY_CLASSES_ROOT` is a merged view of the two, and the per user entries win. So a COM class can be registered with no admin. [HKEY_CLASSES_ROOT key](https://learn.microsoft.com/en-us/windows/win32/sysinfo/hkey-classes-root-key)
- `RegAsm /codebase` writes a `CodeBase` entry so the DLL loads from its own folder instead of the GAC. [Regasm.exe](https://learn.microsoft.com/en-us/dotnet/framework/tools/regasm-exe-assembly-registration-tool)
- What RegAsm writes under `CLSID\{id}\InprocServer32`: Default `mscoree.dll`, `ThreadingModel=Both`, `Class`, `Assembly`, `RuntimeVersion=v4.0.30319`, `CodeBase`, and the same values again under a version subkey. Our `Register-Spike.ps1` writes exactly this.
- The `CodeBase` must look like `file:///C:/path with spaces/x.dll`, with the spaces left as is. A URL-escaped `%20` makes activation fail with `0x80070002` (file not found). Found in G1.

## .NET SDK for building
- .NET 10 SDK 10.0.404 (`latest-sdk` in https://builds.dotnet.microsoft.com/dotnet/release-metadata/10.0/releases.json on 2026-11-22). Installed per user with Microsoft's `dotnet-install.ps1` (https://dot.net/v1/dotnet-install.ps1).
- No .NET Framework 4.8 targeting pack is needed. The NuGet package `Microsoft.NETFramework.ReferenceAssemblies` 1.0.3 (latest on nuget.org) supplies the reference assemblies.
