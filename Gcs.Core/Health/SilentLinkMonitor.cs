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
    private bool _heard;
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
            {
                _lastProgressAt = at;
                _heard = true;
            }
        }
    }

    /// <summary>
    /// Forgets that a frame was ever heard. For a connect or disconnect the operator
    /// asked for; an automatic reopen keeps it, so a lost radio is retried again.
    /// </summary>
    public void Forget()
    {
        lock (_gate)
        {
            _heard = false;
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
    /// True when a link that has delivered frames before has produced nothing for at
    /// least <paramref name="timeout"/>. A vehicle that has not been told to transmit
    /// yet is silent, not broken. A non-positive timeout disables the watchdog.
    /// </summary>
    public bool ShouldRestart(DateTimeOffset now, TimeSpan timeout)
    {
        if (timeout <= TimeSpan.Zero)
            return false;

        lock (_gate)
        {
            return _armed && _heard && now - _lastProgressAt >= timeout;
        }
    }
}
