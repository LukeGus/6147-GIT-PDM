# G1 spike results

Tested on 2026-11-22 in Luke's SOLIDWORKS 2026 SP4.1 (34.4.1), Student Edition, on Windows 11, with the add-in in `addin/Spike`.
Raw log: `%TEMP%\6147Spike\spike.log` on Luke's PC.

## Short answer
- **Add-ins work on Student Edition.** Our .NET Framework 4.8 x64 add-in loads at startup, shows its own task pane, and every API call we need works.
- **Almost everything installs per user.** The DLL goes to `%LOCALAPPDATA%\6147 PDM`, and the COM class and "load at startup" switch go in HKCU. **One key needs admin, once per PC:** `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}`. SOLIDWORKS doesn't read a per user add-in list.
- **"Check out?" on a read-only file works,** and the file becomes saveable without closing and reopening it.

## Results per feature
| Feature | Result | What the log showed |
|---|---|---|
| Loads at startup | Works | `ConnectToSW: SOLIDWORKS 34.4.1, CLR 4.0.30319.42000, 64-bit True` on every start |
| Task pane with WPF (ElementHost) and buttons | Works | `DisplayWindowFromHandlex64 returned True`. Blue "P" tab, pane draws correctly. |
| Typing in a WPF text box in the pane | Works **after a fix** | At first no keys reached the box. The task pane treats our window like a dialog and keeps the keys. Fix: hook the WPF `HwndSource` and answer `WM_GETDLGCODE` with `DLGC_WANTALLKEYS \| DLGC_WANTCHARS \| DLGC_WANTARROWS \| DLGC_WANTTAB`. After that, typing and Backspace work. The real add-in needs the same fix (`SpikePane.HookKeyboard`). |
| List references | Works | On the test assembly, `GetDocumentDependencies2` and `Extension.GetDependencies` both returned the plate part by full path. |
| Read and write a custom property | Works | Read gave `NotPresent`, write gave `AddedOrChanged`, then read gave `ResolvedValue 'hello from 6147'`. After Ctrl+S the property was in the file. |
| Writing a property does not dirty the file | Note | After `Add3`, `GetSaveFlag()` was False. The add-in must save on purpose after it writes properties, not count on SOLIDWORKS asking. |
| PNG preview with SaveAs3 (copy) | Works | 215 KB for the assembly, 236 KB for the plate, under 0.5 s. The open document kept its own path. |
| GLB with SaveAs3 (copy) | Works, **with a quirk** | `SaveAs3` returns ok, but the exporter **puts underscores in place of spaces** in the file name (`6147-27-DT-0100_Test_Assembly.glb`). The spike now renames it back. The file is valid glTF 2.0 (generator `SOLIDWORKSGLTF`), in meters, with one named node per component (`6147-27-DT-0101 Test Plate-1`, `-2`). Good for three.js. 4 to 8 KB, 0.1 s. |
| Make a part and an assembly by API | Works | NewDocument, sketch, extrude, SaveAs3, AddComponent5 all succeeded. The default assembly template on this PC is an MBD one (`MBD\assembly 0250mm and smaller.asmdot`), so G10 should ship our own templates. |
| Event: file open | Works | `DocumentLoadNotify2`, `ActiveModelDocChangeNotify`, `FileOpenPostNotify`, in that order |
| Event: before save | Works | `FileSaveNotify` fires before every save. **Returning 1 cancels the save quietly:** no after save event, no error box, file unchanged. We can use this to stop saves we don't allow. |
| Event: after save | Works | `FileSavePostNotify`. It also fires for each SaveAs copy (PNG, GLB), with saveType 3. |
| Event: modify | Works | `ModifyNotify` fires on the first change after open or after a save. |
| Event: file close | Works | `DestroyNotify2` with `swDestroyNotifyDestroy`. The app level `FileCloseNotify` only fires for `CloseAndReopen`, so don't use it. |
| New files | Works | `FileNewNotify2` with the template path. The title is `Part1` until the first save. |

## Read-only file test
File: a copy of the plate, read-only on disk (`attrib +r`), opened with File > Open.
1. SOLIDWORKS opened it and put **[Read-only]** in the title bar. No popup was reported. `IsOpenedReadOnly()` was True.
2. Luke changed the extrude depth. SOLIDWORKS allowed the change, and `ModifyNotify` fired with read-only True.
3. Our "Check out?" box appeared. We show it with `BeginInvoke` after the event returns, not inside the event.
4. On Yes, we cleared the read-only flag on disk, then called `SetReadOnlyState(false)`, which returned True. `IsOpenedReadOnly()` became False and **[Read-only] left the title bar**, with no reopen.
5. Ctrl+S saved normally, and the new 20 mm depth is in the file (and in the GLB export).

So the G7 check out flow works: take the LFS lock, make the file writable, call `SetReadOnlyState(false)`, and the student keeps working.

## Registration tests
| Test | COM class | SOLIDWORKS add-in entry | Admin? | Result |
|---|---|---|---|---|
| 1 | HKCU\Software\Classes | HKCU\Software\SolidWorks\Addins | No | **Not loaded.** No log, DLL not in the process, no task pane tab. (Tools > Add-Ins was not checked.) |
| 2 | HKCU\Software\Classes | HKLM\SOFTWARE\SolidWorks\Addins | Once, one key | **Loads** at startup, task pane shows. |

Both tests also had `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}` = 1 (per user). Test 3 (everything in HKLM) wasn't needed.

The CodeBase must keep plain spaces (`file:///C:/Users/x/AppData/Local/6147 PDM/...`). A `%20` broke COM activation (`0x80070002`). Checked with a native 64-bit client (`cscript`) before starting SOLIDWORKS.

### What this means for the installer (G9)
- **Per user, no admin:** copy files to `%LOCALAPPDATA%\6147 PDM`, write the COM class under `HKCU\Software\Classes`, set `HKCU\Software\SolidWorks\AddInsStartup\{CLSID}=1`. Updates only replace files.
- **One time per PC, needs admin:** create `HKLM\SOFTWARE\SolidWorks\Addins\{CLSID}` with Default DWORD 1, `Title`, `Description`. The key holds no path, so it never changes between versions. A tiny admin script or a `.reg` file can do it, and IT can push it to school PCs once. It is three values, no files, no services.
- If the HKLM key is missing, the add-in can't load, so the installer must check for it and tell the student to ask IT.
- Building needs no admin either: the .NET SDK installs per user (`scripts/Install-DotnetSdk.ps1`).

## Other notes for G7 and later
- Load interop from SOLIDWORKS's own folder. We copy `sldworks`, `swconst` and `swpublished` next to our DLL, but SOLIDWORKS's copies are found first.
- Keep event handlers short. Anything that shows UI or does Git work should run after the event returns (`BeginInvoke`).
- Read a document's title when you need it, not once at creation. New files get their real name on first save.
- The spike was tested with SOLIDWORKS started normally, not as admin.

## Fallback (not needed)
If add-ins had not loaded, the fallback was a standalone app that drives SOLIDWORKS over COM (`SldWorks.Application`). We would have lost the task pane inside SOLIDWORKS, the "Check out?" prompt on edit, and the before save hook. G1 shows we don't need it.
