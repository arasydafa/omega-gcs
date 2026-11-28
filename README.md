# Omega Ground Control Station

A Windows ground control station for Omega container/payload telemetry. The station is
mission-agnostic: the wire format, payload topology, command table, dashboard limits and
3D model files come from a mission profile rather than hard-coded teams.

The app has three workspaces:

| Workspace | Purpose |
| --- | --- |
| **Operate** | Flight readiness, map/trail, live telemetry, payload twin, camera, CSV switches, CMD console and link transcript |
| **Analyze** | Flight logbook, session replay, altitude/event review, station event log, live graphs, CSV grids and CSV import |
| **Config** | Team identity, serial/TCP/UDP link, MQTT, mission profile editor and appearance |

## Build and run

Requirements:

- Windows 10 2004 or newer
- .NET 10 desktop runtime (the app targets `net10.0-windows10.0.19041`)
- WebView2 Runtime for the 3D globe
- .NET SDK 11.0.1xx for source builds (pinned by `global.json`)

```powershell
dotnet build "Omega Ground Control Station.slnx"
dotnet test Gcs.Tests\Gcs.Tests.csproj
dotnet run --project "Omega Ground Control Station.csproj"
```

The test project targets `net10.0` and covers parsing, profiles, logging, replay rebuilding,
sessions, events, alarms and transport seams. The WPF layer is intentionally thin.

CI (`.github/workflows/build.yml`) builds the solution and runs the suite on a clean
Windows runner. This is also the verification path when a local machine's Smart App Control
policy blocks freshly compiled unsigned binaries.

## Flight workflow

1. Configure the link and mission profile in **Config**.
2. Connect the link in Operate or enable **Connect on station start** in settings.
3. The **Flight readiness** strip checks link, live data, GPS, disk, CSV streams and the
   session. **Start flight** arms every CSV stream, opens a flight session and starts MQTT
   when configured. **End flight** closes the same set.
4. Watch the station-wide alarm banner. It covers link loss/staleness, parser rejects,
   profile limit breaches and session write/link health. Acknowledge, mute or open history
   from the banner.
5. Use **Analyze → Sessions** for the logbook, altitude profile, event markers and map
   playback of the recorded frame stream.
6. Use **Analyze → Events** for the durable command/link/state/alarm timeline.

## Data locations

| Data | Location |
| --- | --- |
| Settings and `appsettings.json` | next to the executable |
| Cumulative CSV logs (`FLIGHT_*.csv`) | `LogDataFile\` next to the executable |
| Raw link captures (opt-in) | `LogDataFile\Raw\` |
| Flight sessions | `LogDataFile\Sessions\SESSION_*\` |
| Daily station events | `LogDataFile\Events\EVENTS_*.jsonl` |
| Crash reports | `LogDataFile\Crash\` |
| Mission profiles | `%LOCALAPPDATA%\OmegaGCS\Profiles\` |

A session folder contains:

- `session.json` — profile snapshot, counters, distance, altitude/satellite range and last state
- `track.csv` — the accepted GPS fixes
- `frames.jsonl` — every accepted live wire line, for map/chart replay
- `events.jsonl` — commands, link transitions, state changes and alarms during the session

CSV logs are cumulative and append-only, matching the legacy station. The session files are
the portable per-flight record. The app never deletes logs automatically; keep an eye on
free disk space (readiness requires at least 200 MB).

## Safety and replay invariants

- Replay frames (CSV or session) never enter the live CSV logs, MQTT, link health or the
  flight session recorder.
- Commands require an open link and, when telemetry is older than five seconds (or has not
  arrived yet), a confirmation that the operator is sending blind.
- Critical profile commands always confirm, even if an older profile says otherwise.
- Session review is blocked while the live link is connected or a live session is recording.
- Only one station instance may run per desktop session; two processes must not share the
  same log and session folders.

## Smart App Control

Recent Windows builds can block newly compiled unsigned DLLs with
`0x800711C7` / “An Application Control policy has blocked this file.” The project keeps
assembly identities stable where possible (`Directory.Build.props`) and pins the SDK, but
any changed assembly gets a new hash. To develop on such a machine, use a build environment
where Smart App Control is off or sign the build outputs with a trusted code-signing
certificate. Do not disable a security control just to run an unsigned build.

## Repository layout

- `Gcs.Core` — models, parser, mission profiles, geo/attitude math, health/alarm registry
- `Gcs.Transport` — serial/TCP/UDP links, MQTT, MJPEG, settings, DPAPI secret protection
- `Gcs.Logging` — CSV logging, raw captures, flight sessions and the event log
- `Gcs.Simulation` — replay engine, CSV loading and flight-log frame rebuilding
- `Gcs.Tests` — xUnit tests for the libraries
- WPF app — services composition, view models and views
