namespace Gcs.Core.Models;

/// <summary>
/// Where a parsed frame came from. Live-link frames are the only ones allowed to
/// drive link health, live CSV logs or MQTT publishing; replayed frames are
/// historical display data even when nothing is connected.
/// </summary>
public enum TelemetryOrigin
{
    /// <summary>Frame arrived from the active telemetry link.</summary>
    Link,

    /// <summary>Frame came from a local CSV replay (simulation source).</summary>
    Replay,
}
