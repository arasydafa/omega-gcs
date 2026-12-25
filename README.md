# Omega Ground Control Station

A Windows ground control station for Omega container/payload telemetry. The station is
mission-agnostic: the wire format, payload topology, command table, dashboard limits and
3D model files come from a mission profile rather than hard-coded teams.

The app has three workspaces:

| Workspace | Purpose |
| --- | --- |
| **Operate** | Flight readiness, map/trail, live telemetry, payload twin, camera, CSV switches, CMD console and link transcript |
| **Analyze** | Flight logbook with search/notes/bundle export, session replay, altitude/temperature/voltage profile, event markers, station event log, live graphs, CSV grids and CSV import |
| **Config** | Team identity, serial/TCP/UDP link, MQTT/TLS, station position, mission profile editor, data folder and appearance |

## Build and run

Requirements:

- Windows 10 2004 or newer
- .NET 10 desktop runtime (the app targets `net10.0-windows10.0.19041`)
- WebView2 Runtime for the 3D globe
- .NET SDK 11.0.1xx for source builds (pinned by `global.json`)

```powershell
dotnet build "Omega Ground Control Station.slnx"
dotnet test Gcs.Tests\Gcs.Tests.csproj
dotnet test Gcs.UiTests\Gcs.UiTests.csproj
dotnet run --project "Omega Ground Control Station.csproj"
```

The domain suite targets `net10.0` and covers parsing, profiles, logging, replay rebuilding,
sessions, events, alarms and transport seams. `Gcs.UiTests` targets Windows, constructs every
workspace view with the real theme and view-model graph, and catches missing resources and
construction-time binding failures.

CI (`.github/workflows/build.yml`) builds the solution, runs the domain suite, runs the
WPF construction smoke test and the FlaUI launch/click test, then verifies a Windows
publish. This is also the verification path when a local machine's Smart App Control
policy blocks freshly compiled unsigned binaries.

## Publish

```powershell
# Needs the .NET 10 Desktop Runtime and WebView2 on the target machine.
.\scripts\publish.ps1 -Runtime win-x64 -Mode framework-dependent -Version 1.2.0

# Bundles the .NET runtime; WebView2 is still a machine prerequisite.
.\scripts\publish.ps1 -Runtime win-x64 -Mode self-contained -Version 1.2.0
```

Output goes to `artifacts\publish\...` (ignored by git). The app is not code-signed; see
the Smart App Control section before deploying to a SAC-enforced machine.

### Installer

After a publish:

```powershell
# Inno Setup 6: https://jrsoftware.org/isinfo.php
.\scripts\build-installer.ps1 -Mode framework-dependent -Version 1.2.0

# Optional: sign the app binaries and installer with an installed CA-issued cert.
.\scripts\build-installer.ps1 -Mode self-contained -Version 1.2.0 -SignThumbprint "THUMBPRINT"
```

The installer lands in `artifacts\installer\`. It is unsigned until `-SignThumbprint` is
supplied. See [`docs/FIELD-HANDOFF.md`](docs/FIELD-HANDOFF.md) for the build/sign/install
commands, pre-flight checklist and HIL/soak acceptance criteria.

## Flight workflow

1. Configure the link, station position and mission profile in **Config**.
2. Connect the link in Operate or enable **Connect on station start** in settings.
3. The **Flight readiness** strip checks link, live data, GPS, disk, CSV streams and the
   session. **Start flight** arms every CSV stream, opens a flight session and starts MQTT
   when configured. **End flight** closes the same set.
4. Watch the station-wide alarm banner. It covers link loss/staleness, parser rejects,
   packet-counter gaps, profile limit breaches and session write/link health. Acknowledge,
   mute or open history from the banner; recent history is restored from the event log
   after a restart. An open link that stops producing accepted frames is closed and
   reopened automatically after the configurable silent-link timeout (default 15 s).
5. Use **Analyze → Sessions** for the logbook, search, notes, the altitude/temperature/
   voltage profile, event markers and map playback of the recorded frame stream. Export a
   summary, GPX track or a complete ZIP bundle for handoff.
6. Use **Analyze → Events** for the durable command/link/state/alarm timeline; filter it by
   text or warnings/alarms only.
7. CMD input keeps the last 100 submitted lines (Up/Down), and the camera panel can save a
   JPEG snapshot.
8. The tray icon can show the station, start/end a flight or exit; **Ctrl+Alt+O** brings the
   window forward and **Ctrl+Alt+F** starts/ends the flight.
9. Settings can switch display units between metric and imperial. Readouts, map distance,
   payload cards, session profile and graphs convert; CSV logs, wire data and manifests stay
   canonical metric. The map also keeps a persisted **reference route** (add current position
   or click-to-place waypoints) for planning; it is not uplinked to the vehicle.
   The map keeps the tiles it has already shown, so before a field deployment with no
   internet, open the launch area at every zoom level and layer you will need. There is no
   bulk download: the tile providers' terms do not allow it.
10. The CMD card shows the last wire-write outcome plus a local command ledger. A command
    shows ECHO SEEN when a later telemetry CMD echo (or a mode change for SIM) matches it;
    a persistent echo from before the send is not accepted, and pending commands become
    UNCONFIRMED after five seconds. This is local correlation, not a protocol ACK.
    Repeated writes are spaced 30 ms apart, and **Resend last** rewrites the newest payload
    after confirmation, which helps when an echo was lost.
11. Frame integrity is profile-driven: coordinates outside the WGS-84 range and
    non-finite numbers are rejected, a forward jump in `packetCount` is reported as lost
    frames, and a mission profile may declare an optional checksum (xor8, sum8,
    crc16-ccitt or crc32). Profiles without a checksum keep the legacy wire exactly.

## Data locations

All writable station data lives under a per-user root, never under the install directory.
On Windows that is `%LOCALAPPDATA%\OmegaGCS\`; set `OMEGAGCS_DATA_DIR` to use a portable
or field-media folder instead. On first run the old next-to-the-executable settings are
copied and the old `LogDataFile` folder is moved when permissions allow; the event log
reports it if the archive had to be left behind.

| Data | Location |
| --- | --- |
| Settings and `appsettings.json` | `%LOCALAPPDATA%\OmegaGCS\appsettings.json` |
| Cumulative CSV logs (`FLIGHT_*.csv`) | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\` |
| Raw link captures (opt-in) | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\Raw\` |
| Flight sessions | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\Sessions\SESSION_*\` |
| Reference route | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\Routes\reference-route.json` |
| Daily station events | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\Events\EVENTS_*.jsonl` |
| Crash reports | `%LOCALAPPDATA%\OmegaGCS\LogDataFile\Crash\` |
| Mission profiles | `%LOCALAPPDATA%\OmegaGCS\Profiles\` |
| Offline map tiles | `%LOCALAPPDATA%\OmegaGCS\MapCache\` |

A session folder contains:

- `session.json` — schema version, operator, notes, profile snapshot, counters, distance, altitude/satellite range and last state
- `track.csv` — the accepted GPS fixes with voltage and temperature
- `frames.jsonl` — every accepted live wire line, for map/chart replay
- `events.jsonl` — commands, link transitions, state changes and alarms during the session

CSV logs are cumulative and append-only, matching the legacy station. The session files are
the portable per-flight record; **Export bundle** zips the whole folder. The app never
deletes logs automatically; keep an eye on free disk space (readiness requires at least
200 MB). Settings has an **Open data folder** shortcut.

## Wire integrity

The station protects the parts of the protocol it can control even when the firmware has
no checksum:

- non-finite numbers (`NaN`, `Infinity`) are rejected, not logged as altitude;
- latitude/longitude outside `[-90, 90]` / `[-180, 180]` are rejected before the map sees
  them; `0,0` remains the legacy "no fix" sentinel;
- when the profile binds `packetCount`, a forward jump is reported as missing frames and a
  backward jump as a firmware counter reset (not data loss);
- a profile can opt into a checksum without any code change:

```json
"wire": {
  "header": "#",
  "footer": "~",
  "delimiter": ",",
  "requireFieldCount": 4,
  "checksum": {
    "kind": "crc16-ccitt",
    "fieldIndex": 3,
    "scope": "fields",
    "format": "hex"
  }
}
```

`scope: "fields"` hashes every field except the checksum field joined by the delimiter;
`scope: "prefix"` hashes only the fields before it (the common trailing-checksum layout).
Algorithms: `xor8`, `sum8`, `crc16-ccitt` (CCITT-FALSE), `crc32` (IEEE). The legacy
reference profile leaves `checksum` null, so its wire is unchanged.

## Safety and replay invariants

- Replay frames (CSV or session) never enter the live CSV logs, MQTT, link health or the
  flight session recorder.
- Commands require an open link and, when telemetry is older than five seconds (or has not
  arrived yet), a confirmation that the operator is sending blind.
- Critical profile commands always confirm, even if an older profile says otherwise. A
  mission-defined command also confirms unless its profile sets `"confirm": false`.
- Confirmation dialogs default to **Cancel**.
- A simulation replay is transmitted only after the operator approves it, only for values
  that are plausible pressures, and the approval is lost when the link drops. A pressure
  profile may hold one value per line or `CMD,$,SIMP,<pascals>` lines.
- A CSV row that cannot be written raises an alarm, and leaving the station while a flight
  is being recorded asks first.
- Session review is blocked while the live link is connected or a live session is recording;
  scrubbing counts as review, and stopping/finishing clears the historical map and graphs
  before live data resumes.
- Only one station instance may run per desktop session; two processes must not share the
  same log and session folders. A restart waits for the previous instance to release the
  single-instance mutex.

## Smart App Control

Recent Windows builds can block newly compiled unsigned DLLs with
`0x800711C7` / “An Application Control policy has blocked this file.” The project keeps
assembly identities stable where possible (`Directory.Build.props`) and pins the SDK, but
any changed assembly gets a new hash.

- **CI is authoritative**: the Windows runner builds and runs the domain and UI smoke suites.
- **WSL2** can run the `net10.0` domain tests locally; it cannot run WPF.
- **A separate Windows 11 VM** (or a physical dev PC) is the practical place to run the WPF
  app with Smart App Control off in the guest.
- **Self-signed certificates do not satisfy Smart App Control.** Only a CA-issued code-signing
  certificate (or Microsoft cloud reputation) is accepted, and every loaded unsigned
  third-party DLL would also need trust. Do not disable Smart App Control on a working host
  just to run an unsigned build.

## Repository layout

- `Gcs.Core` — models, parser, mission profiles, geo/attitude math, health/alarm registry
- `Gcs.Transport` — serial/TCP/UDP links, MQTT, MJPEG, settings, DPAPI secret protection
- `Gcs.Logging` — CSV logging, raw captures, flight sessions and the event log
- `Gcs.Simulation` — replay engine, CSV loading and flight-log frame rebuilding
- `Gcs.Tests` — xUnit tests for the libraries
- `Gcs.UiTests` — Windows WPF construction smoke test
- WPF app — services composition, view models and views

## Mission profiles

Profiles with several telemetry sources are described in [docs/MISSION-PROFILES.md](docs/MISSION-PROFILES.md).

## Map source

The 2D map uses Google tiles unless a MapTiler API key is saved under Config, then Settings.
The key is encrypted for the Windows user. MapTiler's free plan is for non-commercial use
and research, and its terms allow only a temporary personal tile cache, so check them before
relying on cached MapTiler tiles in the field.

For a field without internet, point Config, then Settings, at a raster `.mbtiles` file you
made or are licensed to use (QGIS can export one), then pick the Offline layer. Vector
(`pbf`) files are refused. The station does not download map areas itself.

## On the Operate screen

- **Station position:** the Station button above the map places the station by a map click,
  from the vehicle while it is still beside you, or from Windows. Without any of these,
  distance is measured from the first position heard live and says so. That position does
  not drive the geofence. A position set this way lasts until the app closes.
- **Readouts:** choose which values the small tiles show, including fields the mission
  profile declares. The choice is saved per profile.
- **Short windows** (laptops) show one row of commands with More, and give the readiness
  row to the map while a flight runs.

## License

Copyright (C) 2026 Arasy Dafa Sulistya Kurniawan

This program is free software: you can redistribute it and/or modify it under the terms
of the GNU Affero General Public License, version 3 only, as published by the Free
Software Foundation. It comes without any warranty. See [LICENSE](LICENSE).

Bundled libraries, CesiumJS and the fonts keep their own licences, listed in
[THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
