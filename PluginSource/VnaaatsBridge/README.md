# vNAAATS Bridge (test plugin)

A small vatSys plugin for one job: prove, on a real vatSys install, that a plugin can do what the
vNAAATS FDD will later ask vatSys to do. **It does not talk to the vNAAATS server or to any website.**
Every action is a button in a test window, applied to the aircraft you have selected in vatSys.

Written against the public-beta `vatSys.exe` (assembly version 0.4.9305). Compile-checked against that file;
**not yet run inside vatSys**. That is what this test is for.

## What the buttons call

| Button | vatSys call | What to look for |
|---|---|---|
| 1. Show selected aircraft | reads `FDR` properties | callsign, cleared level, tracked-by-me, controlling sector, remarks |
| 2. Set cleared level | `FDP2.SetCFL(fdr, -1, feet, false, false)` | the level on the label / strip changes; no message is sent |
| 3. Accept jurisdiction | `MMI.AcceptJurisdiction(fdr)` | aircraft becomes yours (tracked) |
| 4. Open handoff menu | `MMI.OpenHandoffMenu(fdr)` | vatSys's own handoff menu opens |
| 5. Open Contact Me menu | `MMI.OpenContactMeMenu(track)` | vatSys's own Contact Me menu opens |
| 6. Open SELCAL window | `MMI.OpenSELCALWindow(fdr)` | vatSys's SELCAL window opens for the aircraft |
| 7. Set status tag | plugin-held text shown by label item `VNAAATS_Status` | text appears on the label |

The SELCAL label item `VNAAATS_Selcal` shows the code from `SEL/XXXX` in the flight plan remarks.

## Build

On Windows with Visual Studio 2019/2022 (or the .NET SDK):

    dotnet build -c Release

The build looks for `bin\vatSys.exe` under `C:\Program Files (x86)\vatSys` (a guess). If yours is elsewhere, add
`-p:VatSysDir="D:\path\to\vatSys"` (the folder that contains `bin\vatSys.exe`).
Result: `bin\Release\net472\VnaaatsBridge.dll`.

## Install and test

1. Copy `VnaaatsBridge.dll` into the `Plugins` folder of the vatSys profile you are testing
   (for this project: `Documents\vatSys Files\Profiles\<profile name>\Plugins\`). Restart vatSys.
2. To see the status tag and SELCAL on the label, add these two lines to a `<DataLine>` in the profile's
   `Labels.xml` (the same way `NAT_Popup` is used there):

       <Item Type="VNAAATS_Status" />
       <Item Type="VNAAATS_Selcal" />

3. **Use the vatSys sweatbox / offline mode, not the live VATSIM network.** Buttons 3 to 6 can send
   messages to other controllers and pilots.
4. Menu bar: Windows > "vNAAATS Bridge test". Select an aircraft, press the buttons, and copy the log
   box contents (including any FAILED lines) back to the project so the next step is based on what
   really happened.

## Next steps (after the test)

* Read the vNAAATS server's aircraft and command feed and apply commands to vatSys (same calls as above).
* Send vatSys changes (`OnFDRUpdate`) back to the server.
* Decide how Contact Me is sent (vatSys has no public "send" call, only its own menu).
