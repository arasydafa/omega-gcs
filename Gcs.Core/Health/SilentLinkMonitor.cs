namespace Gcs.Core.Health;

/// <summary>
/// Remembers when the current link last made progress, so the station can distinguish
/// "the port is still open" from "telemetry is still arriving". A link can stay
/// connected forever while the radio is dead; this monitor is what turns that silence
/// into a restart instead of a stale screen.
/// </summary>
public sealed class SilentLinkMonitor
{
    private readonly object _gate = new();
    private bool _armed;
    private DateTimeOffset _lastProgressAt;

    /// <summary>Arms the monitor when a link opens. Call again after every reopen.</summary>
    public void LinkOpened(DateTimeOffset at)
    {
        lock (_gate)
        {
            _armed = true;
            _lastProgressAt = at;
        }
    }

    /// <summary>Records an accepted frame. Ignored while no link is armed.</summary>
    public void Progress(DateTimeOffset at)
    {
        lock (_gate)
        {
            if (_armed)
                _lastProgressAt = at;
        }
    }

    /// <summary>Disarms the monitor; a closed link is not expected to produce frames.</summary>
    public void LinkClosed()
    {
        lock (_gate)
        {
            _armed = false;
        }
    }

    /// <summary>
    /// True when the armed link has produced nothing for at least
    /// <paramref name="timeout"/>. A non-positive timeout disables the watchdog.
    /// </summary>
    public bool ShouldRestart(DateTimeOffset now, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
            return false;

        lock (_gate)
        {
            return _armed && now - _lastProgressAt >= timeout;
        }
    }
}
