# Mission profiles with several streams

A profile is a JSON file (comments allowed). Profiles in the app's `Profiles` folder are
built in; your own go in `%LOCALAPPDATA%\OmegaGCS\Profiles`. Pick one in the profile
manager. Editing a built-in profile saves a copy in your folder.

Start from `Profiles/cansat-2027.json` (two sources) or `Profiles/rocket-example.json`
(one source, different wire format). No code change is needed.

## Wire

| Key | Meaning |
|---|---|
| `header`, `footer` | Frame markers, also wrapped around sent commands. Either may be empty. |
| `delimiter` | `,` `;` or `\|`. |
| `requireFieldCount` | Must be `0` with streams; each stream has its own length. |
| `checksum` | Optional. With streams it must use `"lastField": true`. |
| `commandTerminator` | Appended to every command. Default: a carriage return when there is no footer, nothing otherwise. |

## Streams

A frame belongs to the first stream that matches. The **first stream drives the station**:
readouts, map, graphs, preflight, command confirmation and loss tracking. Other streams
appear on Analyze > Streams and get their own CSV file. If the first stream has no
position, the map follows a stream that does.

| Key | Meaning |
|---|---|
| `name` | Stream name. |
| `matchIndex` with `matchEquals` or `matchSuffix` | Which frames belong here. Omit all three only on the last stream. |
| `fields` | `name`, `index` (0-based), `type` (`int`, `double`, `text`), `unit`, `role`. |
| `fieldCount` | Exact column count, when the frame has columns you do not name. |
| `exportFile` | CSV name; `{team}` and `{stream}` are replaced. |

A frame with more or fewer columns than declared is rejected. A blank value stays blank;
it is never shown as zero.

Roles: `teamId`, `missionTime`, `packetCount`, `mode`, `state`, `altitude`,
`temperature`, `voltage`, `gpsTime`, `latitude`, `longitude`, `gpsAltitude`,
`satellites`, `commandEcho`. Numeric roles need `int` or `double`.

CSV logging for stream profiles follows the **Container** log switch and keeps every
column of each frame.

## Commands and simulation

`commands` entries are templates such as `CMD,{team},MEC,{device},{state}`. A command
asks for confirmation unless it sets `"confirm": false`.

`simulationCommand`, for example `CMD,{team},SIMP,{value}`, sets how a simulated
pressure value is sent. Without it the reference form `#CMD,team,SIMP,value~` is used.

## Limits of this version

- Text frames only; no binary protocols.
- A dashboard limit names a stream in `scope` and one of its numeric columns in `field`,
  for example `{ "scope": "pocketqube", "field": "VOLTAGE", "min": 3.5, "severity": "danger" }`.
  In the profile manager, streams and their limits are edited as JSON.
- Give accelerometer columns the roles `accelX`, `accelY`, `accelZ` (and magnetometer
  columns `magX`, `magY`, `magZ`) to get an estimated roll, pitch and heading. The
  estimate assumes X forward, Y left, Z up, reading +1 g on Z when level.
- A command is confirmed only from the first stream's echo. A command that only a
  second source acknowledges stays unconfirmed: check that source on the Streams tab
  before sending it again.
- The profile manager does not edit streams; change the JSON file.
