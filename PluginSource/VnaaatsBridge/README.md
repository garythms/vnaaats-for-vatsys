# vNAAATS Bridge (test plugin)

A vatSys plugin that lets the **vNAAATS FDD control vatSys**, built as a test: it connects to the vNAAATS server the same way
the EuroScope plugin does, carries out the FDD's commands in vatSys, and reports what happened (or what failed) back to the
server and into its own window and log. So you test from the FDD itself, with no code to edit or rebuild between tests.

Written against the public-beta `vatSys.exe` (1.4.20, assembly 0.4.9305). Compile-checked against that file and its command
handling checked against the server's real command output; **not yet run inside vatSys**. That is what this test is for.

## What the FDD buttons do in vatSys

| FDD command | What the plugin does in vatSys | Result to look for |
|---|---|---|
| Track | takes the aircraft without activation or estimates: plain accept, else accept naming your own sector, else inhibit then accept (activation only with `takeactivate=1`); then `FDP2.SetCFL` if a level was given; notes SELCAL | aircraft becomes yours; the result line lists each step with the vatSys state before and after |
| Untrack | `FDP2.HandoffToNone` | aircraft released |
| Transfer | `MMI.HandoffJurisdiction` to the sector whose callsign matches the target (else opens the handoff menu) | handoff offered |
| SELCAL | opens vatSys's SELCAL window for the aircraft and notes the code | window opens; you press its send button |
| Contact Me | selects the aircraft and opens vatSys's Contact Me menu | menu opens; you pick the frequency |
| Highlight | selects the aircraft | aircraft selected |
| (automatic) | every poll, a flight plan with no live track is coupled to the live VATSIM track with the same callsign (`RDP.Couple`); local to this vatSys, logged as `Auto-couple`; `autocouple=0` turns it off | aircraft shows as coupled without touching the Flight Plan window |
| Takeover (relief) | same as Track without level | aircraft becomes yours |
| RCL message, plan and route edits | not supported yet (reported back as failed with that message) | |

Also sent to the server:
* **Tracking changes** (every few seconds, whether they came from the FDD or were done by hand in vatSys): when you take
  an aircraft, release it, or offer it to another controller, the plugin tells the server (`/TrackChange`) so the FDD shows
  it as tracked by you. When you take an aircraft it also updates the server's flight record (level, Mach, SELCAL, tracked by):
  the record is read back from the server first and everything else is sent unchanged, so the route and times are kept.
  If the server has no record for the aircraft, only the tracking change is sent.
* the aircraft you select in vatSys (the FDD follows it), the list of aircraft you track, and a copy of the plugin log
  (`remotelog=1`).

The manual test window (Windows > "vNAAATS Bridge test") shows the link status and the live log, and still has buttons
to try each vatSys call by hand on the selected aircraft.

The label items `VNAAATS_Status` and `VNAAATS_Selcal` (see Labels.xml below) show a status tag and the SELCAL code.

## Build

On Windows with Visual Studio 2019/2022 (or the .NET SDK):

    dotnet build -c Release

The build looks for `bin\vatSys.exe` under `C:\Program Files (x86)\vatSys` (a guess). If yours is elsewhere, add
`-p:VatSysDir="D:\path\to\vatSys"` (the folder that contains `bin\vatSys.exe`).
Result: `bin\Release\net472\VnaaatsBridge.dll`.

## Install and test

1. Copy `VnaaatsBridge.dll` into the `Plugins` folder of the vatSys profile you are testing
   (for this project: `Documents\vatSys Files\Profiles\<profile name>\Plugins\`).
   Next to it, copy `vnaaats-bridge.cfg.example` to `vnaaats-bridge.cfg` and put your own plugin key in it
   (the `key=` value from the EuroScope plugin's `vnaaats.cfg`). Restart vatSys.
2. To see the status tag and SELCAL on the label, add these two lines to a `<DataLine>` in the profile's
   `Labels.xml` (the same way `NAT_Popup` is used there):

       <Item Type="VNAAATS_Status" />
       <Item Type="VNAAATS_Selcal" />

3. **Use the vatSys sweatbox, not the live VATSIM network.** Tracking, handoff and Contact Me can send
   messages to other controllers and pilots. Also do not run EuroScope on the same position at the same time:
   both would report the tracked list and selected aircraft for it.
4. Connect vatSys, open the FDD, log in on the same position (or set `me=` in the cfg to it) and use the FDD's
   Track / Transfer / SELCAL / Contact Me buttons. Open Windows > "vNAAATS Bridge test" to see each command and its result.
   Keep the log lines (especially FAILED ones) to report back; the same lines are kept in `vnaaats-bridge.log` next
   to the dll and, with `remotelog=1`, on the server.

## Not done yet

* Of the flight plan changes made inside vatSys, only the **cleared level** and the **SELCAL** (`SEL/xxxx` in the remarks)
  are sent to the server, for aircraft you track. A **route** change is not: the server keeps the route as a list of fixes
  with an estimate for each, and turning vatSys's route into that list needs to be checked against what vatSys really
  reports, so it waits for the first live test results.
* Contact Me and SELCAL only open vatSys's own window or menu (vatSys has no public "send" call for Contact Me).
* Sending the RCL message to a pilot, and flight plan edits from the FDD.
* A handoff offered in vatSys also makes the server send the pilot its CPDLC "contact" message (as it does for EuroScope).
  On the sweatbox the aircraft is not on the real CPDLC network, so the server should simply find nobody to send to;
  on the live network it will reach real pilots.

## Stopping it

Tick "Pause the bridge" in the test window to stop it collecting commands and sending anything, or remove the dll from the
`Plugins` folder and restart vatSys.


## Traffic filter (0.6)

`Relevance.cs` decides, per aircraft, whether it is oceanic traffic: inside one of the profile's oceanic volumes (`Volumes.xml`), or its predicted
route (`FDR.Trajectory`, sampled every 10 NM along each leg) enters one within `relevantminutes` (default 60) at its ground speed (at least 250 kt),
and for `tailminutes` (default 15) afterwards. Other tracks are hidden through the plugin's `SelectASDTrackColour` hook (fully transparent colour)
and/or by switching `Track.HasASDLabel` off. Whether vatSys honours either is being tested. `tests/RelevanceTest.cs` checks the decision against the
profile's real boundaries (build it with mono and run it with the path to Volumes.xml).


## EuroScope look (0.7)

`TagData.cs` fetches `/GetAllFlightData` every 10 s (plugin key) and draws the EuroScope plugin's tag through custom label items
(`VNAAATS_Callsign`, `_Level`, `_LevelReq`, `_Speed`, `_SpeedReq`, `_Handoff`, `_Equip`, `_TypeDest`, `_Scratch`, `_NtStar`, `_Owner`), laid out by the
test `Labels.xml` (branch `euroscope-look-test`), and colours the symbol in `SelectASDTrackColour`. Colours are the EuroScope plugin's (`Styles.h`).
`estags=0` turns it off. `tests/TagDataTest.cs` checks the colour rules.

## Relevant controllers (0.8)
`AtcFilter.cs` decides which controllers count (same rule as the web display's neighbour list); `AtcWindow.cs` switches vatSys's ATC list off and shows only those. `atclist=off` disables it. `tests/AtcTest.cs` checks the rule.
