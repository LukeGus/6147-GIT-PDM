# G12 test report

Completed November 24, 2026. The checks used the private G12 repo on CT 104 and SOLIDWORKS 2026 SP4.1 on Luke's PC. The add-in build was 0.9.5 with MinGit 2.56.1 and Git LFS 3.8.1. Three pings to the container ranged from 139 to 143 ms and averaged 141 ms. A and B used separate Gitea logins, vault clones and SOLIDWORKS processes under one Windows login. The installed add-in loaded in Luke's normal SOLIDWORKS session.

| Check | Result | Evidence |
|---|---|---|
| Assembly, card and preview | Automatic checks passed | SOLIDWORKS saved a drivetrain assembly with three new parts and two REV library parts. The portal indexed seven valid cards and showed saved previews for the new files. B's clean clone downloaded matching, read-only CAD and opened all five references in SOLIDWORKS from that clone. |
| Lock and update | Passed | B owned the lock. A's edit triggered the read-only dialog naming B and left the saved bytes unchanged. The server rejected A's plain Git push with B named in the reply. After B checked in, Get latest updated the part in A's open assembly from 6 mm to 9 mm. |
| Rename and move | Automatic checks passed | The first run picked the production copy of a same-named library part. The add-in now looks for known references inside the active vault. A moved a part to a different folder and checked in its assembly and drawing. B updated and reopened the assembly with all five references in its own clone. |
| Release and revise | Automatic checks passed | The model and drawing were protected by the same release at A and B. Plain Git changes to either path were refused. Retrying an interrupted upload completed the same A release. The A title block and PDF showed A, and the Shop page listed revision B and served a PDF showing B and the matching part number. The PDF, STEP and STL hashes matched at A. |
| Offline | Passed | A checked out the part and disconnected Tailscale. The private portal stopped answering. A saved a 12 mm edit in SOLIDWORKS, reconnected and checked in. B downloaded matching bytes and opened the 12 mm part in SOLIDWORKS. The add-in integration suite also passed the queued check-in test. |
| Recovery | Automatic checks passed | Live SOLIDWORKS rollback added a history version. The pane restored a deleted part, then deleted and restored a two-file folder with its cards. The add-in suite refused to overwrite a local file on restore. The portal suite verified that only an Admin can break another person's lock. |
| Speed | Measured the small and large assemblies | The small assembly and its associated files took 35.17 s to check in with previews uploaded inline and 24.60 s after moving preview uploads to the background. Its fresh clone took 7.53 s and opened in 1.69 s. The 48,531,847-byte assembly took 97.80 s to check in during a concurrent push, including 14.01 s for B's check-in and 66.3 s in A's Git push. A fresh clone took 15.62 s and matched the author's SHA256. SOLIDWORKS opened and resolved all 17 embedded parts in 3.02 s. Tailscale showed a direct connection at 136 to 139 ms. |
| Concurrent work and names | Automatic checks passed | The portal suite issued 50 distinct numbers in parallel. B pushed while A's large assembly was open. The add-in released SOLIDWORKS's file handle for the rebase and then reloaded the assembly, so both commits survived. The add-in now uses Git's actual path spelling when SOLIDWORKS reports a mixed-case extension in uppercase. |
| Cleanup | Passed | Removed the G12 repo and its portal records. The Windows work folders and shared rehearsal copy went to the Recycle Bin. The team vault and shared portal test branch kept their commits. Used test numbers stay reserved. |

The final runs passed all 60 add-in tests, 74 portal API tests, 20 web unit tests and 10 server hook checks. The standalone SOLIDWORKS check passed. The browser run passed both sign-ins and the Shop PDF check.

## Steps for another run

1. A makes the subsystem assembly with three numbered parts and two library parts, then checks in. B gets latest, opens the assembly, and checks each part, its card and its portal preview.
2. B checks out a part. A tries to edit it and records the name on the read-only message. B changes the shape and checks in. A gets latest with the assembly open and checks the part changed.
3. A uses **Rename or move** to move a used part to a different folder. Both users reopen the assembly and check its references. Use a name with spaces and mixed case.
4. A releases the model and its drawing at A, revises both, then releases at B. Compare the drawing title block and the Shop PDF at both revisions.
5. A checks out a different part. Turn off Tailscale, confirm the portal does not load, edit and save the part, then turn Tailscale back on and check it in. B gets latest and checks the change.
6. Check in a broken part, then roll it back in **History**. Delete a folder and restore its files together from **Deleted files**. Leave a test lock on and use an Admin account to break it after the Team account has tried.
