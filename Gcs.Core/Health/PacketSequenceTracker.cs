namespace Gcs.Core.Health;

/// <summary>What one accepted frame did to the packet-count sequence.</summary>
public sealed record PacketSequenceObservation(
    int PacketCount,
    int MissingFrames,
    bool IsReset,
    bool IsDuplicate);

/// <summary>Accumulated sequence quality for the health surface and event log.</summary>
public sealed record PacketSequenceSnapshot(
    int? LastPacketCount,
    long TotalMissingFrames,
    int Gaps,
    int Resets,
    int Duplicates,
    int LastGapMissingFrames,
    DateTimeOffset? LastGapAt,
    DateTimeOffset? LastResetAt);

/// <summary>
/// Tracks the firmware packet counter when the mission profile binds one. A forward
/// jump means frames were lost on the wire; a backward jump means the firmware restarted
/// its counter (a reboot or an explicit reset) and is not counted as loss. This is a
/// protocol-agnostic integrity signal: a profile without <c>packetCount</c> simply never
/// produces observations.
/// </summary>
public sealed class PacketSequenceTracker
{
    private readonly object _gate = new();
    private bool _hasLast;
    private int _last;
    private long _totalMissing;
    private int _gaps;
    private int _resets;
    private int _duplicates;
    private int _lastGapMissing;
    private DateTimeOffset? _lastGapAt;
    private DateTimeOffset? _lastResetAt;
    private readonly Queue<(DateTimeOffset At, int Missing)> _recent = new();

    /// <summary>How far back <see cref="Recent"/> may look.</summary>
    public static readonly TimeSpan RecentLimit = TimeSpan.FromMinutes(5);

    /// <summary>Frames received and missing within <paramref name="window"/> before <paramref name="now"/>.</summary>
    public (int Received, int Missing) Recent(DateTimeOffset now, TimeSpan window)
    {
        lock (_gate)
        {
            int received = 0;
            int missing = 0;
            foreach ((DateTimeOffset at, int gap) in _recent)
            {
                if (now - at > window)
                    continue;
                received++;
                missing += gap;
            }

            return (received, missing);
        }
    }

    private void Remember(DateTimeOffset at, int missing)
    {
        _recent.Enqueue((at, missing));
        while (_recent.Count > 0 && at - _recent.Peek().At > RecentLimit)
            _recent.Dequeue();
    }

    /// <summary>Records one accepted packet count. Negative counts are ignored.</summary>
    public PacketSequenceObservation Observe(int packetCount, DateTimeOffset at)
    {
        if (packetCount < 0)
            return new PacketSequenceObservation(packetCount, 0, false, false);

        lock (_gate)
        {
            if (!_hasLast)
            {
                _hasLast = true;
                _last = packetCount;
                Remember(at, 0);
                return new PacketSequenceObservation(packetCount, 0, false, false);
            }

            if (packetCount == _last)
            {
                _duplicates++;
                return new PacketSequenceObservation(packetCount, 0, false, true);
            }

            if (packetCount < _last)
            {
                _resets++;
                _lastResetAt = at;
                _last = packetCount;
                Remember(at, 0);
                return new PacketSequenceObservation(packetCount, 0, true, false);
            }

            int missing = packetCount - _last - 1;
            if (missing > 0)
            {
                _gaps++;
                _totalMissing += missing;
                _lastGapMissing = missing;
                _lastGapAt = at;
            }

            _last = packetCount;
            Remember(at, missing);
            return new PacketSequenceObservation(packetCount, missing, false, false);
        }
    }

    /// <summary>Thread-safe snapshot for the one-second health poll.</summary>
    public PacketSequenceSnapshot Snapshot
    {
        get
        {
            lock (_gate)
            {
                return new PacketSequenceSnapshot(
                    _hasLast ? _last : null,
                    _totalMissing,
                    _gaps,
                    _resets,
                    _duplicates,
                    _lastGapMissing,
                    _lastGapAt,
                    _lastResetAt);
            }
        }
    }

    /// <summary>
    /// Forgets the current baseline. Used when the active mission profile changes, so a
    /// counter that belongs to another wire format is not mistaken for a gap or reset.
    /// </summary>
    public void Reset()
    {
        lock (_gate)
        {
            _hasLast = false;
            _last = 0;
            _totalMissing = 0;
            _gaps = 0;
            _resets = 0;
            _duplicates = 0;
            _lastGapMissing = 0;
            _lastGapAt = null;
            _lastResetAt = null;
            _recent.Clear();
        }
    }
}
