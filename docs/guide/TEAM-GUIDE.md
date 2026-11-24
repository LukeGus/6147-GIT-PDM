# 6147 PDM Team Guide

Fusion saved versions for you. In SOLIDWORKS, you save to your PC and **Check in** to share a version with the team. The PDM keeps those versions in a shared place called the vault. **Check out** gives you the right to edit a file and lets everyone else know who has it.

## Set up this PC once

1. Wait for the team lead to send the portal link, your sign-in details and the steps to connect. In a browser, sign in with your temporary password. Gitea will ask you to choose your own password. Use the new password for both the portal and the add-in.
2. Close SOLIDWORKS. On the portal home page, click **Get 6147 PDM for Windows** and run the student installer. It adds the 6147 tab to the SOLIDWORKS you already have. If the download shows a certificate warning, ask the team lead for the team certificate. If the tab does not appear after setup, ask school IT or a PC admin to run the machine installer once on that PC.
3. Open SOLIDWORKS. Click the team logo in the task pane on the right, then **Sign in**. Finish in the browser and return to SOLIDWORKS.
4. Keep the vault folder the add-in offers. It uses `C:\6147 Vault` or a `6147 Vault` folder in your Windows profile if the first path is blocked. Click **Set up vault** to see the folders.
5. Keep your subsystem and **01 Library** checked. Clear folders you do not need, then click **Download** and wait. You can add folders later with **Folders** at the bottom of the 6147 tab.

![Setup pane showing the vault folder and folder checkboxes](images/pick-folders.png)

The example shows **Library**. Pick **01 Library** on your PC.

## Work on a file

1. At the start of the session, click **Get latest** in the 6147 tab.
2. Select the file in the tab and click **Check out**. Double-click the file to open it if it is closed. Check out each file you actually need to change.
3. Edit and save in SOLIDWORKS. Save keeps the changes on this PC.
4. Click **Check in**. Pick the files you changed, including any new parts the assembly uses. Fill in missing fields if asked. Write a short comment like “Moved the motor holes 5 mm to clear the frame.” Confirm the check-in and wait for it to finish.
5. Leave **Keep checked out so I can keep working** clear at the end of your session. That gives the next person a turn. If the add-in says the check-in is waiting to send, keep the vault on this PC and reconnect so it can finish.

![Check-in pane showing the comment box and yellow Check in button](images/check-in.png)

## Make a new part or drawing

1. Click **New file** in the 6147 tab. Pick **Part**, **Assembly** or **Drawing** and use the team template. For a part or assembly, pick the subsystem and enter a short description. For a drawing, pick its model.
2. Let the add-in assign the name and number. In `6147-27-DT-0104 Bracket`, `6147` is the team, `27` is the season, `DT` means Drivetrain and `0104` identifies the part. Assembly numbers end in `00`. A drawing shares its model's number.
3. Open **Data card** from the file's right-click menu. Check Number, Description, Designer and Subsystem. Save and check in when the file is ready to share.

## Use a library part

1. Open your assembly and check it out. In the 6147 tab, click **Library** and find the part under **Hardware** or **COTS**. COTS means parts we buy, like motors.
2. Click the part name to insert it. Pick the right size and version. Use the shared hardware files for screws and nuts. Keep those files in the library so the assembly can find them on any team PC.
3. If the part is missing from the library, ask the team lead to add it. Check the real part for tight fits.

## Release a part for the shop

1. Check the model and drawing. Fill in the material for parts and the process for parts and assemblies. For a bought part, include its vendor and vendor part number.
2. Save and check in the model and drawing. Right-click the model in the 6147 tab and pick **Release**. Enter a comment, choose **Make shop package** and wait for the upload. The add-in needs to check out the model and its drawings to stamp the revision. If someone else has a lock, ask them to check in first. Anyone on the team can release.
3. Open **Shop** in the portal. Match the part number and revision letter, then download the file the shop needs. Mark **Made** when the part is done. To change a released model later, choose **Revise** in the 6147 tab and enter a reason. Check in the changes and release the next revision.

![Sample Shop row showing a part number, revision and download links](images/shop.png)

## Five team rules

1. Make new vault files through **New file** in the 6147 tab.
2. Use **Rename or move** in the 6147 tab so other files can still find your part.
3. Check in at least once each day you edit. Write what you changed.
4. Edit vault files in the vault. Keep working copies there.
5. Send only **Released** files to the CNC, printer or vendor.

## Help when something goes wrong

- **Red lock.** Select the file to see who has it. Ask them to check in. If they are away, ask a team admin. Only an admin can break someone else's lock.
- **Push refused.** The server stopped the check-in. Read the message in the 6147 tab, keep your edits and follow the note. If a file is released, talk to the team about revising it. If you are stuck, send the team lead the file name and the error text.
- **Missing references.** Cancel the browse prompt before picking a copy from another folder. In the 6147 tab, run **Get latest** and download the missing parts or their folders. Reopen the assembly or drawing. Ask the team lead if the warning stays.
- **Cannot connect.** Check the team connection and open the portal in your browser. Keep working only on files you already have checked out. Save on this PC. Check-ins that show **waiting to send** go through after you reconnect. Check that they finish before switching PCs.
- **Saved outside the vault.** Keep the file where it is and ask the team lead how to bring it in. If an assembly uses it, keep the assembly too. The team lead can help keep the links between files intact.
- **Lost my work.** For a checked-in version, open **History** in the 6147 tab and try **Open read-only**. For a deleted file, open **History**, then **Deleted files**, and choose **Restore**. If you only saved on this PC, keep that vault and ask the team lead for help before using **Undo** or reinstalling.
