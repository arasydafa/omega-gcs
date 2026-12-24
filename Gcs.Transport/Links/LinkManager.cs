namespace Gcs.Transport.Links;

/// <summary>
/// Owns an ordered list of links (first = highest priority) and keeps exactly one of
/// them active. <see cref="Open"/> opens the first link that can open; when the active
/// link faults, the manager automatically fails over to the next openable link and
/// raises <see cref="ActiveChanged"/>. If no backup can take over, the fault is
/// surfaced through <see cref="Faulted"/> and <see cref="LastError"/>.
///
/// The manager owns the links it is given: <see cref="Dispose"/> disposes them.
/// Events fire on whatever thread raised them (the link's reader thread on faults,
/// the caller's thread on open/close) — marshalling is the subscriber's job.
/// </summary>
public sealed class LinkManager : IDisposable
{
    private readonly List<ITelemetryLink> _links;
    private readonly object _gate = new();

    private ITelemetryLink? _active;
    private bool _switching;

    /// <summary>Counts Close() calls, so a failover that was under way can tell it was cancelled.</summary>
    private int _closes;
    private bool _disposed;

    public LinkManager(IEnumerable<ITelemetryLink> links)
    {
        _links = links.ToList();
        if (_links.Count == 0)
            throw new ArgumentException("At least one link is required.", nameof(links));

        foreach (ITelemetryLink link in _links)
            link.Faulted += OnLinkFaulted;
    }

    /// <summary>All configured links, in priority order.</summary>
    public IReadOnlyList<ITelemetryLink> Links => _links;

    /// <summary>The link carrying traffic, or null when no link could be opened.</summary>
    public ITelemetryLink? Active
    {
        get
        {
            lock (_gate)
            {
                return _active;
            }
        }
    }

    /// <summary>Health of the active link; <see cref="LinkHealth.Down"/> when none is active.</summary>
    public LinkHealth Health => Active?.Health ?? LinkHealth.Down;

    /// <summary>Why no link is up (open failure, failover exhausted, ...); null while active.</summary>
    public string? LastError { get; private set; }

    /// <summary>Telemetry relayed from the active link (switches with it).</summary>
    public event EventHandler<string>? LineReceived;

    /// <summary>Raised only when a fault could not be absorbed by failover.</summary>
    public event EventHandler<string>? Faulted;

    /// <summary>The active link changed (initial open or failover). Null = none left.</summary>
    public event EventHandler<ITelemetryLink?>? ActiveChanged;

    /// <summary>Opens links in priority order until one succeeds. False with <see cref="LastError"/> when none can.</summary>
    public bool Open()
    {
        var failures = new List<string>();

        foreach (ITelemetryLink link in _links)
        {
            if (link.Open())
            {
                Activate(link, raiseChanged: true);
                LastError = null;
                return true;
            }

            failures.Add($"{link.Kind} ({link.Description}): {link.LastError ?? "unknown error"}");
        }

        LastError = failures.Count == 0 ? "No link configured." : string.Join("; ", failures);
        return false;
    }

    /// <summary>Closes the active link (the other links stay as they are).</summary>
    public bool Close()
    {
        ITelemetryLink? active;
        lock (_gate)
        {
            active = _active;
            _active = null;
            _closes++;
        }

        if (active is not null)
        {
            active.LineReceived -= OnActiveLine;
            active.Close();
            ActiveChanged?.Invoke(this, null);
        }

        return true;
    }

    /// <summary>Writes a command payload to the active link; false when none is up.</summary>
    public bool Send(string data)
        => Active?.Send(data) ?? false;

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;

        foreach (ITelemetryLink link in _links)
        {
            link.Faulted -= OnLinkFaulted;
            link.LineReceived -= OnActiveLine;
            link.Dispose();
        }

        lock (_gate)
        {
            _active = null;
        }
    }

    private void OnActiveLine(object? sender, string line)
        => LineReceived?.Invoke(this, line);

    private void OnLinkFaulted(object? sender, string message)
    {
        if (sender is not ITelemetryLink failed)
            return;

        int closes;
        lock (_gate)
        {
            // Only the active link's fate moves traffic; stray faults from idle links
            // (or a fault raised while we are already switching) are ignored.
            if (_switching || !ReferenceEquals(_active, failed))
                return;

            _switching = true;
            closes = _closes;
        }

        try
        {
            // The failed link has already torn itself down; look for a backup.
            ITelemetryLink? backup = null;
            foreach (ITelemetryLink candidate in _links)
            {
                if (ReferenceEquals(candidate, failed))
                    continue;

                if (candidate.Open())
                {
                    backup = candidate;
                    break;
                }
            }

            if (backup is null)
            {
                lock (_gate)
                {
                    if (_closes != closes)
                        return;

                    _active = null;
                }

                failed.LineReceived -= OnActiveLine;
                LastError = $"{failed.Kind} ({failed.Description}) faulted: {message}; no backup link available.";
                Faulted?.Invoke(this, LastError);
                ActiveChanged?.Invoke(this, null);
                return;
            }

            // False when the operator disconnected while the backup was opening.
            if (!Activate(backup, raiseChanged: true, unlessClosedSince: closes))
            {
                backup.Close();
                return;
            }

            LastError = null;
        }
        finally
        {
            lock (_gate)
            {
                _switching = false;
            }
        }
    }

    private bool Activate(ITelemetryLink link, bool raiseChanged, int? unlessClosedSince = null)
    {
        ITelemetryLink? previous;
        lock (_gate)
        {
            // Checked under the same lock that sets the link, so Close() cannot slip between.
            if (unlessClosedSince is int closes && _closes != closes)
                return false;

            previous = _active;
            _active = link;
        }

        if (previous is not null && !ReferenceEquals(previous, link))
            previous.LineReceived -= OnActiveLine;

        link.LineReceived += OnActiveLine;

        if (raiseChanged && !ReferenceEquals(previous, link))
            ActiveChanged?.Invoke(this, link);

        return true;
    }
}
