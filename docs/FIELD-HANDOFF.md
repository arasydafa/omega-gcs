# Field handoff and HIL checklist

This document is the bridge between the green CI build and a station that has actually
flown. CI proves parsing, logging, UI construction and loopback links; it cannot prove a
radio, a COM port, a GPS fix or a four-hour run.

## 1. Build, sign and install

```powershell
# Framework-dependent (smaller; target needs .NET 10 Desktop Runtime + WebView2)
.\scripts\publish.ps1 -Runtime win-x64 -Mode framework-dependent -Version 1.2.0

# Self-contained (bundles .NET; WebView2 is still required)
.\scripts\publish.ps1 -Runtime win-x64 -Mode self-contained -Version 1.2.0

# Installer. Pass -SignThumbprint only when the CA-issued certificate is installed.
.\scripts\build-installer.ps1 `
    -Mode framework-dependent `
    -Version 1.2.0 `
    -SignThumbprint "THUMBPRINT"
```

`build-installer.ps1` reads the published executable version when `-Version` is omitted,
finds Inno Setup 6, and checks the installer signature status at the end. The signer script
also accepts individual files:

```powershell
.\scripts\sign.ps1 -Path @(
    "artifacts\publish\win-x64-framework-dependent\Omega Ground Control Station.exe",
    "artifacts\publish\win-x64-framework-dependent\Omega Ground Control Station.dll",
    "artifacts\installer\OmegaGCS-Setup-1.2.0.exe"
) -Thumbprint "THUMBPRINT"
```

With `-SignThumbprint`, every unsigned `.exe` and `.dll` in the publish folder is signed
before the installer is compiled, and the installer is signed afterwards.

Self-signed certificates do not satisfy Smart App Control. A machine with SAC enforced
needs a CA-issued code-signing certificate (and trust for the loaded third-party DLLs), or
the app must run on a VM/physical PC where SAC is off.

## 2. Before leaving for the site

- [ ] Install the signed build and launch it once. Confirm the **Config → Station data**
      path is under `%LOCALAPPDATA%\OmegaGCS` (or the intended `OMEGAGCS_DATA_DIR`).
- [ ] Select the mission profile and verify its wire header/footer, field count, checksum
      (if any), limits and command table.
- [ ] Set the station team id, GCS position and radial geofence.
- [ ] Configure the serial port, baud, **frame terminator** and **command terminator**.
      The reference firmware uses `\n\r` frames and a `~` footer.
- [ ] While still online, open the launch area at each zoom level and layer the operation
      needs, then disconnect and confirm the map still draws it.
- [ ] Start a short ground test: connect, watch LIVE, send a safe command and confirm
      ECHO SEEN or UNCONFIRMED is shown honestly.
- [ ] Verify **Start flight** creates a session folder and that **End flight** closes it.
- [ ] Reboot the station and confirm settings, link, route and cache survive.
- [ ] Check free disk space; readiness requires at least 200 MB.

## 3. HIL / radio test

Run this with the real radio pair, the real flight firmware and a representative laptop.

| Test | Pass criterion |
| --- | --- |
| Link open | Telemetry becomes LIVE within two frame periods |
| Frame integrity | No unexpected `Frame rejected`; a forced corrupted frame is rejected |
| Packet gaps | Pull the antenna briefly; `TELEMETRY GAP`/event log shows missing counts, then clears |
| Silent link | Leave the radio powered but stop the transmitter; after the configured timeout the link closes/reopens |
| Command echo | Send a harmless command; ECHO SEEN appears, or UNCONFIRMED after 5 s |
| Command spacing | Five-write command does not wedge the firmware or drop later frames |
| Resend | **Resend last** rewrites the payload and creates a new ledger entry |
| Terminator change | Switch RX/TX terminators to the firmware's actual values and reconnect |
| Map offline | Disable Wi-Fi/Ethernet, pan inside the cached area; tiles stay visible |
| Session replay | Reopen the session in Analyze and compare map/graphs with the live run |
| Restart recovery | Kill the station mid-session; on restart the session is marked interrupted and can be reviewed |

## 4. Soak run

Run at least **two hours** (four for a flight campaign), at the real telemetry rate:

- [ ] No unhandled exception dialog or crash report.
- [ ] Working set and GDI/handle counts stable (Task Manager → Details, add columns).
- [ ] CSV/raw/session files grow; no write errors in the event log.
- [ ] Command latency and echo behaviour unchanged at the end.
- [ ] Reconnect and silent-link restart still work after the soak.
- [ ] Map stays responsive with the trail at its 5,000-point cap.
- [ ] Disk free space remains above the readiness threshold.

Record the station version, profile, radio model, baud, test duration and any anomaly in
the session notes or a handoff note.

## 5. Known limitations

- No wire-level ACK exists in the reference protocol; ECHO SEEN is local correlation.
- Mission/waypoint upload is not implemented; the route is a planning aid.
- Field limits are profile-defined; a profile with no limits raises no range alarms.
- The geofence is radial around the GCS, not a polygon.
- Third-party DLLs in the publish folder are not signed by this project.
- HIL and soak results cannot be produced by CI; they require the radio hardware.
