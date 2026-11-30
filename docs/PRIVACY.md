# Privacy

The 6147 PDM add-in and `pdm.exe` only talk to the server your team runs. For FRC Team 6147 that is https://git.tonkabots.site/ and https://pdm.tonkabots.site/. The addresses are in `pdm.settings.json` next to the add-in.

What goes to that server:
- Your username and password when you sign in. After that, a sign in token is used.
- The CAD files you check in, with your check in note and the data card values.
- Which files you check out, so the team can see who has what.
- A check for add-in updates when SOLIDWORKS opens.

What stays on your PC:
- Your sign in token, saved in Windows Credential Manager.
- Logs, in the add-in's `logs` folder. They are deleted after a few days.
- Your copy of the vault.

There is no tracking, no ads and no data sent to anyone else. The team admins can see what is on the team server.

To stop all of it, sign out in the 6147 tab and remove 6147 PDM from Windows **Installed apps**.
