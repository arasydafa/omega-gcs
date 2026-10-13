namespace Gcs.Transport.Links;

/// <summary>Connection state of a telemetry link.</summary>
public enum LinkHealth
{
    /// <summary>Not open (never opened, closed, or torn down).</summary>
    Down,

    /// <summary>Open() in progress.</summary>
    Connecting,

    /// <summary>Open and carrying traffic.</summary>
    Up,

    /// <summary>Open but failing repeatedly (bad cable, unreachable host); a failover
    /// manager treats this as a switch trigger.</summary>
    Degraded,
}

/// <summary>
/// Link-agnostic telemetry transport: receives newline-delimited frames (raised via
/// <see cref="LineReceived"/>) and accepts command writes (<see cref="Send"/>).
/// Serial ports, TCP sockets, UDP sockets and replay sources all implement it, so the
/// station above never learns which physical link it is talking to.
/// </summary>
public interface ITelemetryLink : IDisposable
{
    /// <summary>Short link kind for logs and settings, e.g. "serial", "tcp", "udp".</summary>
    string Kind { get; }

    /// <summary>Human description of the endpoint, e.g. "COM3 @ 115200" or "10.0.0.5:5000".</summary>
    string Description { get; }

    /// <summary>Connection state; see also <see cref="IsConnected"/> and <see cref="LastError"/>.</summary>
    LinkHealth Health { get; }

    /// <summary>True while the link is open for traffic.</summary>
    bool IsConnected { get; }

    /// <summary>Why the link faulted or is unavailable; null while healthy.</summary>
    string? LastError { get; }

    /// <summary>Raised for every complete line received (line terminators stripped).</summary>
    event EventHandler<string>? LineReceived;

    /// <summary>Raised on transport-level failures (cable yanked, connection reset, ...).</summary>
    event EventHandler<string>? Faulted;

    /// <summary>Opens the link. Returns false with <see cref="LastError"/> on failure; never throws.</summary>
    bool Open();

    /// <summary>Closes the link. Safe to call when already closed.</summary>
    bool Close();

    /// <summary>Writes one command payload. False when the link is down.</summary>
    bool Send(string data);
}
