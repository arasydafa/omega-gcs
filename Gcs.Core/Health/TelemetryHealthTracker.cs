using Gcs.Core.Models;

namespace Gcs.Core.Health;

/// <summary>How fresh the last accepted telemetry frame is.</summary>
public enum TelemetryHealthState
{
    /// <summary>No frame has been accepted yet; the readouts have no meaning.</summary>
    NoData,

    /// <summary>A frame arrived within the stale window.</summary>
    Live,

    /// <summary>The last frame is older than the stale window but not lost yet.</summary>
    Stale,

    /// <summary>The last frame is older than the lost window, or the link faulted.</summary>
    Lost,
}

/// <summary>Immutable view of the telemetry health at one instant.</summary>
public sealed record TelemetryHealthSnapshot(
    TelemetryHealthState State,
    TimeSpan? Age,
    int AcceptedFrames,
    int RejectedFrames,
    int RejectsSinceAccept,
    string? LastRejectReason,
    bool LinkFaulted,
    string? LinkFaultMessage);

/// <summary>
/// Tracks frame freshness and parser rejections without touching the UI. The view model
/// samples it once per second; the snapshot is what the banner, pill and stale readouts
/// bind to. A link fault wins over a recent frame because no further frames can arrive.
/// </summary>
public sealed class TelemetryHealthTracker
{
    private readonly TimeSpan _staleAfter;
    private readonly TimeSpan _lostAfter;

    private DateTime? _lastAcceptedUtc;
    private int _acceptedFrames;
    private int _rejectedFrames;
    private int _rejectsSinceAccept;
    private string? _lastRejectReason;

    private bool _linkFaulted;
    private string? _linkFaultMessage;

    /// <summary>Creates a tracker; <paramref name="lostAfter"/> must not be shorter than stale.</summary>
    public TelemetryHealthTracker(TimeSpan staleAfter, TimeSpan lostAfter)
    {
        if (staleAfter <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(staleAfter), "The stale window must be positive.");
        if (lostAfter < staleAfter)
            throw new ArgumentOutOfRangeException(nameof(lostAfter), "The lost window cannot be shorter than the stale window.");

        _staleAfter = staleAfter;
        _lostAfter = lostAfter;
    }

    /// <summary>
    /// Records an accepted link frame: clears the reject streak and any link fault.
    /// Replayed frames are historical display data, not link traffic, and are ignored.
    /// </summary>
    public void FrameAccepted(DateTime utcNow, TelemetryOrigin origin = TelemetryOrigin.Link)
    {
        if (origin != TelemetryOrigin.Link)
            return;

        _lastAcceptedUtc = utcNow;
        _acceptedFrames++;
        _rejectsSinceAccept = 0;
        _linkFaulted = false;
        _linkFaultMessage = null;
    }

    /// <summary>Records a rejected frame; the reason is kept for the banner.</summary>
    public void FrameRejected(string? reason)
    {
        _rejectedFrames++;
        _rejectsSinceAccept++;
        _lastRejectReason = string.IsNullOrWhiteSpace(reason) ? "unparseable frame" : reason.Trim();
    }

    /// <summary>Records a link fault; the next accepted frame clears it.</summary>
    public void LinkFaulted(string? message)
    {
        _linkFaulted = true;
        _linkFaultMessage = string.IsNullOrWhiteSpace(message) ? "link closed" : message.Trim();
    }

    /// <summary>Samples the current state. A clock that moves backwards clamps the age to zero.</summary>
    public TelemetryHealthSnapshot Snapshot(DateTime utcNow)
    {
        TimeSpan? age = null;
        if (_lastAcceptedUtc is { } last)
        {
            TimeSpan elapsed = utcNow - last;
            age = elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }

        TelemetryHealthState state;
        if (_linkFaulted)
            state = TelemetryHealthState.Lost;
        else if (age is null)
            state = TelemetryHealthState.NoData;
        else if (age <= _staleAfter)
            state = TelemetryHealthState.Live;
        else if (age <= _lostAfter)
            state = TelemetryHealthState.Stale;
        else
            state = TelemetryHealthState.Lost;

        return new TelemetryHealthSnapshot(
            state,
            age,
            _acceptedFrames,
            _rejectedFrames,
            _rejectsSinceAccept,
            _lastRejectReason,
            _linkFaulted,
            _linkFaultMessage);
    }
}
