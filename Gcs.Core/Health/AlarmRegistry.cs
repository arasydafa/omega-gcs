namespace Gcs.Core.Health;

/// <summary>Urgency of one station alarm.</summary>
public enum AlarmSeverity
{
    Info,
    Warning,
    Danger,
}

/// <summary>What happened to one alarm.</summary>
public enum AlarmChangeKind
{
    Raised,
    Updated,
    Acknowledged,
    Cleared,
    /// <summary>Only the live reading changed: not a new event, so nothing is logged or sounded.</summary>
    Refreshed,
}

/// <summary>
/// One alarm snapshot. Active alarms have <see cref="ClearedAt"/> null; history keeps
/// the state at the moment of the change so an acknowledged or cleared alarm can still
/// be reviewed.
/// </summary>
public sealed record Alarm(
    string Key,
    AlarmSeverity Severity,
    string Title,
    string Message,
    DateTimeOffset RaisedAt,
    bool Acknowledged,
    DateTimeOffset? ClearedAt)
{
    /// <summary>The latest measured value. Kept out of <see cref="Message"/> so a moving number
    /// does not turn an acknowledged alarm into a new one.</summary>
    public string Reading { get; init; } = string.Empty;
}

/// <summary>One registry transition, consumed by the alarm view model.</summary>
public sealed record AlarmChange(AlarmChangeKind Kind, Alarm Alarm);

/// <summary>
/// Central active-alarm / history registry. It is deliberately UI-free: link health,
/// profile limits and recording health all raise the same kind of alarm, and the station
/// has one place to decide what is urgent, what is acknowledged and what has cleared.
///
/// Raising an identical alarm repeatedly is a no-op (the health timer runs every second),
/// while a severity or message change raises a fresh unacknowledged entry. History is
/// bounded so a long flight cannot grow the station without limit.
/// </summary>
public sealed class AlarmRegistry
{
    public const int DefaultHistoryLimit = 500;

    private readonly object _gate = new();
    private readonly Dictionary<string, Alarm> _active = new(StringComparer.Ordinal);
    private readonly List<Alarm> _history = new();

    public AlarmRegistry(int historyLimit = DefaultHistoryLimit)
    {
        if (historyLimit <= 0)
            throw new ArgumentOutOfRangeException(nameof(historyLimit));
        HistoryLimit = historyLimit;
    }

    public int HistoryLimit { get; }

    public event EventHandler<AlarmChange>? Changed;

    /// <summary>Active alarms, most urgent first, then newest first.</summary>
    public IReadOnlyList<Alarm> Active
    {
        get
        {
            lock (_gate)
            {
                return _active.Values
                    .OrderByDescending(alarm => SeverityRank(alarm.Severity))
                    .ThenByDescending(alarm => alarm.RaisedAt)
                    .ToArray();
            }
        }
    }

    /// <summary>All recorded transitions, newest first.</summary>
    public IReadOnlyList<Alarm> History
    {
        get
        {
            lock (_gate)
            {
                return _history.AsEnumerable().Reverse().ToArray();
            }
        }
    }

    public int ActiveCount
    {
        get
        {
            lock (_gate)
            {
                return _active.Count;
            }
        }
    }

    public int UnacknowledgedCount
    {
        get
        {
            lock (_gate)
            {
                return _active.Values.Count(alarm => !alarm.Acknowledged);
            }
        }
    }

    /// <summary>
    /// Raises or updates an alarm. A same-severity, same-message repeat is ignored so a
    /// one-second health poll does not spam the history.
    /// </summary>
    public void Raise(
        string key, AlarmSeverity severity, string title, string message,
        DateTimeOffset? at = null, string reading = "")
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        DateTimeOffset now = at ?? DateTimeOffset.UtcNow;
        AlarmChange? change = null;

        lock (_gate)
        {
            if (_active.TryGetValue(key, out Alarm? existing))
            {
                if (existing.Severity == severity
                    && string.Equals(existing.Message, message, StringComparison.Ordinal)
                    && string.Equals(existing.Title, title, StringComparison.Ordinal))
                {
                    if (string.Equals(existing.Reading, reading, StringComparison.Ordinal))
                        return;

                    Alarm refreshed = existing with { Reading = reading };
                    _active[key] = refreshed;
                    change = new AlarmChange(AlarmChangeKind.Refreshed, refreshed);
                }
                else
                {
                    var updated = new Alarm(key, severity, title ?? string.Empty, message ?? string.Empty, now, false, null)
                    {
                        Reading = reading,
                    };
                    _active[key] = updated;
                    AddHistory(updated);
                    change = new AlarmChange(AlarmChangeKind.Updated, updated);
                }
            }
            else
            {
                var raised = new Alarm(key, severity, title ?? string.Empty, message ?? string.Empty, now, false, null)
                {
                    Reading = reading,
                };
                _active[key] = raised;
                AddHistory(raised);
                change = new AlarmChange(AlarmChangeKind.Raised, raised);
            }
        }

        Notify(change);
    }

    /// <summary>Clears an active alarm; a no-op when it was already cleared.</summary>
    public void Clear(string key, DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        DateTimeOffset now = at ?? DateTimeOffset.UtcNow;
        AlarmChange? change = null;

        lock (_gate)
        {
            if (!_active.Remove(key, out Alarm? alarm))
                return;

            var cleared = alarm with { ClearedAt = now };
            AddHistory(cleared);
            change = new AlarmChange(AlarmChangeKind.Cleared, cleared);
        }

        Notify(change);
    }

    /// <summary>Clears every active alarm whose key starts with <paramref name="prefix"/>.</summary>
    public void ClearByPrefix(string prefix, DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(prefix))
            return;

        string[] keys;
        lock (_gate)
        {
            keys = _active.Keys
                .Where(key => key.StartsWith(prefix, StringComparison.Ordinal))
                .ToArray();
        }

        foreach (string key in keys)
            Clear(key, at);
    }

    /// <summary>Marks one active alarm acknowledged; the alarm remains active until cleared.</summary>
    public void Acknowledge(string key, DateTimeOffset? at = null)
    {
        if (string.IsNullOrWhiteSpace(key))
            return;

        DateTimeOffset now = at ?? DateTimeOffset.UtcNow;
        AlarmChange? change = null;

        lock (_gate)
        {
            if (!_active.TryGetValue(key, out Alarm? alarm) || alarm.Acknowledged)
                return;

            var acknowledged = alarm with { Acknowledged = true };
            _active[key] = acknowledged;
            AddHistory(acknowledged);
            change = new AlarmChange(AlarmChangeKind.Acknowledged, acknowledged);
        }

        Notify(change);
    }

    public void AcknowledgeAll(DateTimeOffset? at = null)
    {
        foreach (string key in Active.Select(alarm => alarm.Key))
            Acknowledge(key, at);
    }

    /// <summary>True when the active set contains the key.</summary>
    public bool Contains(string key)
    {
        lock (_gate)
        {
            return _active.ContainsKey(key);
        }
    }

    private void AddHistory(Alarm alarm)
    {
        _history.Add(alarm);
        if (_history.Count > HistoryLimit)
            _history.RemoveRange(0, _history.Count - HistoryLimit);
    }

    private void Notify(AlarmChange? change)
    {
        if (change is null)
            return;

        try
        {
            Changed?.Invoke(this, change);
        }
        catch
        {
            // A subscriber must never break the station.
        }
    }

    private static int SeverityRank(AlarmSeverity severity) => severity switch
    {
        AlarmSeverity.Danger => 2,
        AlarmSeverity.Warning => 1,
        _ => 0,
    };
}
