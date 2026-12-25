using System.Globalization;
using Gcs.Core.Models;

namespace Gcs.Core.Commands;

/// <summary>Local delivery state of one sent command.</summary>
public enum CommandOutcomeState
{
    Pending,
    Confirmed,
    Unconfirmed,
    WriteFailed,
}

/// <summary>One command entry in the station's command ledger.</summary>
public sealed record CommandLedgerEntry(
    long Id,
    string Label,
    string Payload,
    int SendCount,
    int BaselinePacketCount,
    DateTimeOffset SentAt,
    CommandOutcomeState State,
    DateTimeOffset? ResolvedAt,
    string? Evidence,
    string? BaselineEcho,
    string? BaselineMode)
{
    /// <summary>What each second telemetry source last showed before the send, by stream name.</summary>
    public IReadOnlyDictionary<string, SourceBaseline>? Secondary { get; init; }
}

/// <summary>A source's counter, echo and mode just before a command was written.</summary>
public sealed record SourceBaseline(int PacketCount, string? Echo, string? Mode);

/// <summary>
/// Correlates commands with telemetry without inventing a wire acknowledgement. A
/// command starts <see cref="CommandOutcomeState.Pending"/> after a successful write;
/// the next accepted container frames are checked for a matching CMD echo (or a matching
/// SIM mode) and resolve it as confirmed. If no evidence arrives within the timeout it
/// becomes unconfirmed, never silently successful.
///
/// This is deliberately a local, bounded ledger; it never blocks the command path.
/// </summary>
public sealed class CommandLedger
{
    public const int MaxEntries = 50;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private readonly List<CommandLedgerEntry> _entries = new();
    private long _nextId;
    private bool _disposed;

    public TimeSpan Timeout { get; init; } = DefaultTimeout;

    public event EventHandler? Changed;

    /// <summary>Entries, newest first.</summary>
    public IReadOnlyList<CommandLedgerEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return _entries.ToArray();
            }
        }
    }

    public CommandLedgerEntry RecordSent(
        string label,
        string payload,
        int sendCount,
        int baselinePacketCount,
        DateTimeOffset at,
        string? baselineEcho = null,
        string? baselineMode = null,
        IReadOnlyDictionary<string, SourceBaseline>? secondary = null)
    {
        CommandLedgerEntry entry = NewEntry(
            label,
            payload,
            sendCount,
            baselinePacketCount,
            at,
            CommandOutcomeState.Pending,
            baselineEcho,
            baselineMode) with { Secondary = secondary };
        Add(entry);
        return entry;
    }

    public CommandLedgerEntry RecordWriteFailure(
        string label,
        string payload,
        int sendCount,
        int baselinePacketCount,
        DateTimeOffset at,
        string? baselineEcho = null,
        string? baselineMode = null)
    {
        CommandLedgerEntry entry = NewEntry(
            label,
            payload,
            sendCount,
            baselinePacketCount,
            at,
            CommandOutcomeState.WriteFailed,
            baselineEcho,
            baselineMode);

        lock (_gate)
        {
            entry = entry with { ResolvedAt = at, Evidence = "write failed" };
            InsertLocked(entry);
        }

        Notify();
        return entry;
    }

    /// <summary>
    /// Checks one accepted frame against every pending command. A command sent before
    /// the baseline frame is not allowed to match an older echo.
    /// <paramref name="secondary"/> names the stream when the frame is not from the
    /// primary source; it is then compared with that source's own baseline, and cannot
    /// confirm anything if it had not been heard before the send.
    /// </summary>
    public void Observe(
        ContainerTelemetry container, DateTimeOffset at, bool hasPacketCount = true, string? secondary = null)
    {
        if (_disposed)
            return;

        string echo = Normalize(container.CmdEcho);
        bool changed = false;

        lock (_gate)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                CommandLedgerEntry entry = _entries[i];
                if (entry.State != CommandOutcomeState.Pending)
                    continue;

                var baseline = new SourceBaseline(
                    entry.BaselinePacketCount, entry.BaselineEcho, entry.BaselineMode);
                if (secondary is not null
                    && (entry.Secondary is null || !entry.Secondary.TryGetValue(secondary, out baseline!)))
                {
                    continue;
                }

                // A counter reset makes every later frame look older than the send, so
                // for a reset command a lower count is the expected newer frame.
                if (!hasPacketCount && baseline.PacketCount > 0)
                    continue;

                bool counterRestarted = container.PacketCount < baseline.PacketCount
                    && entry.Payload.Contains("RESET", StringComparison.OrdinalIgnoreCase);

                if (container.PacketCount <= baseline.PacketCount
                    && baseline.PacketCount > 0
                    && !counterRestarted)
                {
                    continue;
                }

                string? evidence = EvidenceFor(
                    entry.Payload,
                    echo,
                    container.Mode,
                    Normalize(baseline.Echo ?? string.Empty),
                    baseline.Mode);
                if (evidence is null)
                    continue;

                _entries[i] = entry with
                {
                    State = CommandOutcomeState.Confirmed,
                    ResolvedAt = at,
                    Evidence = secondary is null ? evidence : $"{evidence} from {secondary}",
                };
                changed = true;
            }
        }

        if (changed)
            Notify();
    }

    /// <summary>Expires pending commands that never produced evidence.</summary>
    public void Sweep(DateTimeOffset at)
    {
        if (_disposed)
            return;

        bool changed = false;

        lock (_gate)
        {
            for (int i = 0; i < _entries.Count; i++)
            {
                CommandLedgerEntry entry = _entries[i];
                if (entry.State != CommandOutcomeState.Pending)
                    continue;

                if (at - entry.SentAt < Timeout)
                    continue;

                _entries[i] = entry with
                {
                    State = CommandOutcomeState.Unconfirmed,
                    ResolvedAt = at,
                    Evidence = "no telemetry echo within timeout",
                };
                changed = true;
            }
        }

        if (changed)
            Notify();
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    private CommandLedgerEntry NewEntry(
        string label,
        string payload,
        int sendCount,
        int baselinePacketCount,
        DateTimeOffset at,
        CommandOutcomeState state,
        string? baselineEcho,
        string? baselineMode)
        => new(
            Interlocked.Increment(ref _nextId),
            label ?? string.Empty,
            payload ?? string.Empty,
            sendCount,
            baselinePacketCount,
            at,
            state,
            null,
            null,
            baselineEcho,
            baselineMode);

    private void Add(CommandLedgerEntry entry)
    {
        lock (_gate)
        {
            InsertLocked(entry);
        }

        Notify();
    }

    private void InsertLocked(CommandLedgerEntry entry)
    {
        _entries.Insert(0, entry);
        while (_entries.Count > MaxEntries)
            _entries.RemoveAt(_entries.Count - 1);
    }

    /// <summary>
    /// Matches the command tail against the container cmd echo. SIM commands are also
    /// confirmed by an observed mode *change*. A persistent echo/mode from before the
    /// send is not evidence that the new command was executed.
    /// </summary>
    private static string? EvidenceFor(
        string payload,
        string echo,
        string mode,
        string baselineEcho,
        string? baselineMode)
    {
        string tail = CommandTail(payload);
        if (tail.Length == 0)
            return null;

        if (echo.Length > 0
            && !string.Equals(echo, baselineEcho, StringComparison.Ordinal)
            && EchoMatches(tail, echo))
        {
            return "telemetry CMD echo";
        }

        bool modeChanged = !string.Equals(mode, baselineMode, StringComparison.OrdinalIgnoreCase);

        if (modeChanged
            && tail.Contains("SIMACTIVATE", StringComparison.Ordinal)
            && string.Equals(mode, "S", StringComparison.OrdinalIgnoreCase))
        {
            return "telemetry mode S";
        }

        if (modeChanged
            && tail.Contains("SIMDISABLE", StringComparison.Ordinal)
            && string.Equals(mode, "F", StringComparison.OrdinalIgnoreCase))
        {
            return "telemetry mode F";
        }

        return null;
    }

    /// <summary>
    /// Suffix/exact matching, with a minimum echo length. The firmware may prepend
    /// CMD/team segments, but a two-letter echo such as "ON" must never confirm every
    /// command that happens to contain those letters.
    /// </summary>
    private static bool EchoMatches(string tail, string echo)
    {
        if (string.Equals(echo, tail, StringComparison.Ordinal))
            return true;

        const int MinimumEchoLength = 4;
        if (echo.Length < MinimumEchoLength || tail.Length < MinimumEchoLength)
            return false;

        return echo.EndsWith(tail, StringComparison.Ordinal)
            || tail.EndsWith(echo, StringComparison.Ordinal);
    }

    /// <summary>Command segments without the CMD lead and numeric team token.</summary>
    private static string CommandTail(string payload)
    {
        string raw = payload.Trim().TrimStart('#').TrimEnd('~');
        string[] segments = raw.Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            return string.Empty;

        int start = 0;
        if (segments.Length > 0 && string.Equals(segments[0].Trim(), "CMD", StringComparison.OrdinalIgnoreCase))
            start = 1;

        if (segments.Length > start
            && int.TryParse(segments[start].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
        {
            start++;
        }

        return Normalize(string.Concat(segments.Skip(start)));
    }

    private static string Normalize(string value)
    {
        Span<char> buffer = value.Length <= 128 ? stackalloc char[value.Length] : new char[value.Length];
        int length = 0;

        foreach (char c in value)
        {
            if (char.IsLetterOrDigit(c))
                buffer[length++] = char.ToUpperInvariant(c);
        }

        return new string(buffer[..length]);
    }

    private void Notify()
    {
        try
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // A subscriber must never break the command path.
        }
    }
}
