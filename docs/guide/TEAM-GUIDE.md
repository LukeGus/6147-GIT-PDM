# 6147 PDM Team Guide

Fusion saved versions for you. In SOLIDWORKS, you save to your PC and **Check in** to share a version with the team. The PDM keeps those versions in a shared place called the vault. **Check out** gives you the right to edit a file and lets everyone else know who has it.

## Set up this PC once

1. Wait for the team lead to send the portal link, your sign-in details and the steps to connect. In a browser, sign in with your temporary password. Gitea will ask you to choose your own password. Use the new password for both the portal and the add-in.
2. Close SOLIDWORKS. In the portal, click the download button at the top (Get the SOLIDWORKS add-in), then **Get 6147 PDM for Windows**, then run the Windows `.msi` from step 2. If setup says the PC needs the machine setup, or the team logo is missing after setup, ask school IT or a PC admin to run the step 1 machine setup once on that PC.
3. In SOLIDWORKS, click the team logo in the right task pane, then **Sign in**. Finish in the browser and return to SOLIDWORKS.
4. Click **Set up vault**. All folders download by default. Use **Downloads** at the bottom of the pane to skip folders you rarely use.

## Work on a file

1. Expand your season or use **Search files** in the 6147 tab. Search for any part by name or number. Safe team updates arrive automatically. Use **Get latest** at the bottom of the pane when you need to retry.
2. Select the file in the tab and click **Check out**. Double-click the file to open it if it is closed. Check out each file you actually need to change.
3. Edit and save in SOLIDWORKS. Save keeps the changes on this PC.
4. Click **Check in**. Pick the files you changed, including any new parts the assembly uses. Write a short comment like “Moved the motor holes 5 mm to clear the frame.” Confirm the check-in and wait for it to finish.
5. Leave **Keep checked out so I can keep working** clear at the end of your session. That gives the next person a turn. If the add-in says the check-in is waiting to send, keep the vault on this PC and reconnect so it can finish.

![Check-in pane showing the comment box and yellow Check in button](images/check-in.png)

## No add-in? Work on the website

School PCs often cannot install the add-in. You can do the same work on the portal website.

1. Open the file in the portal and choose **Check out**.
2. Choose **Download to edit**. An assembly or drawing comes as a zip with every part it uses. Unzip it into `C:\6147 Vault` if you can, or into Documents. Keep the folders as they are.
3. Open it in SOLIDWORKS and make your changes. Press **Save** (for an assembly, **File, Save All**). Keep the same file names.
4. In the portal, go to **Check in** and drop the saved files there. The portal checks each one: the right name, real content, and that it has your changes.
5. Fill in anything the data card still needs, write what you changed, and choose **Check in**.

Good to know:
- New parts: use **New file** in the portal to get a number and the team template. Save with the exact name it shows, then drop the file on **Check in**. In **Browse**, each folder also has **New file** and **Upload files**, so new files go straight into that folder.
- For a big assembly, use **File, Pack and Go, Save to Zip file** and drop the zip.
- The website cannot read which parts an assembly uses. When you add or remove parts, update **Parts in this assembly** on the check in page so the BOM stays right.
- Renaming or moving a file that other files use only works from the 6147 tab, so the assemblies update too.
- To release from the website, choose **More, Release new revision**, then upload the STEP, STL, DXF or PDF files it asks for.
- If someone else has a file, choose **Ask to check in**. They see your message on their Home page.

## Make a new part or drawing

1. Click **New file**, select the type and subsystem, and enter a name. For a drawing, choose its model. The selected or open model is picked for you when possible.
2. Click **Create**. The add-in chooses the team template, assigns the number, and saves the file in your subsystem. A drawing uses its model's number and folder.
3. Select the file and use **Data card** in its details whenever you need to edit the file's details. Pick a material for each part configuration. Enter a measured mass only when you have weighed the real part. Leave that field blank to use the SOLIDWORKS mass. The assembly uses the resulting mass.

## Use a library part

1. Open your assembly and check it out. In the 6147 tab, click **Library**. Type in the search box (a name, a vendor part number, or a size like `10-32`) or pick a category. Parts you used last are under **Recent**.
2. Click the part name to insert it, or drag it into the assembly. Pick the right size and version. Use the shared hardware files for screws and nuts. Keep those files in the library so the assembly can find them on any team PC.
3. On the website, **Library** has the same search and categories. Open a part to see it in 3D, or download it.
4. Check the real part for tight fits.

## Add a part to the library

1. On the vendor's product page, download the STEP file (sometimes in a ZIP).
2. On the website, open **Library** and choose **Add a part**. Drop the file in, then fill in the vendor, the vendor part number, a short name and the category. You can do the same from **Add a part** in the 6147 tab.
3. Someone with SOLIDWORKS and the 6147 tab turns it into a part. On their PC, **Library** shows the waiting parts and a **Make them now** button. You get a notice when the part is in the library.
4. Open the new part, check it looks right, then release it.

## Release a part for the shop

1. Check the model and drawing. Fill in the material for parts and the process for parts and assemblies. For a bought part, choose **Purchased** and enter the supplier and part number.
2. Save and check in the model and drawing. Right-click the model in the 6147 tab and pick **Release**. Enter a comment, choose **Make shop package** and wait for the upload. The add-in needs to check out the model and its drawings to stamp the revision. If someone else has a lock, ask them to check in first. Anyone on the team can release.
3. Open **Done** in SOLIDWORKS to open the released drawing or model and see who released it. In the portal, open **Done** to download the shop files. Mark **Made** when the part is done. You can keep working on a released part: check it out, change it and check it in like normal. The shop keeps making the released revision. When the new version is ready, choose **Release new revision**. It replaces the old one in **Done**.

![Sample released part showing a part number, revision and download links](images/shop.png)

## Five team rules

1. Make new vault files through **New file** in the 6147 tab.
2. Use **Rename or move** in the 6147 tab so other files can still find your part.
3. Check in at least once each day you edit. Write what you changed.
4. Edit vault files in the vault. Keep working copies there.
5. Send only **Released** files to the CNC, printer or vendor.

## Help when something goes wrong

- **Red lock.** Select the file to see who has it. Ask them to check in. If they are away, ask a team admin. Only an admin can break someone else's lock.
- **Push refused.** The server stopped the check-in. Read the message in the 6147 tab, keep your edits and follow the note. If you are stuck, send the team lead the file name and the error text.
- **Missing references.** Cancel the browse prompt before picking a copy from another folder. In the 6147 tab, run **Get latest** and download the missing parts or their folders. Reopen the assembly or drawing. Ask the team lead if the warning stays.
- **Cannot connect.** Check the team connection and open the portal in your browser. Keep working only on files you already have checked out. Save on this PC. Check-ins that show **waiting to send** go through after you reconnect. Check that they finish before switching PCs.
- **Saved outside the vault.** Keep the file where it is and ask the team lead how to bring it in. If an assembly uses it, keep the assembly too. The team lead can help keep the links between files intact.
- **Lost my work.** For a checked-in version, open **History** in the 6147 tab and try **Open read-only**. For a deleted file, choose **Deleted files** at the bottom of the pane and select **Restore**. If you only saved on this PC, keep that vault and ask the team lead for help before using **Undo** or reinstalling.
