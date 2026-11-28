using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gcs.Logging;

/// <summary>What raised one station event; the string form is what lands in the JSONL file.</summary>
public enum FlightEventKind
{
    Session,
    Command,
    Link,
    Telemetry,
    Alarm,
    Note,
}

/// <summary>Operator-facing urgency of one event.</summary>
public enum FlightEventSeverity
{
    Info,
    Warning,
    Danger,
}

/// <summary>
/// One line in the station event log. It is deliberately small and flat so the JSONL can
/// be read by a person, a spreadsheet or a post-flight script without a schema tool.
/// </summary>
public sealed record FlightEvent
{
    public DateTimeOffset At { get; init; }

    public FlightEventKind Kind { get; init; } = FlightEventKind.Note;

    public FlightEventSeverity Severity { get; init; } = FlightEventSeverity.Info;

    public string Message { get; init; } = string.Empty;

    /// <summary>Optional raw payload, command line or fault detail; null when not needed.</summary>
    public string? Detail { get; init; }

    /// <summary>Subsystem that raised it: session, command, link, telemetry, alarm, station.</summary>
    public string Source { get; init; } = "station";
}

/// <summary>
/// Always-on JSONL event log for the station, plus a per-session mirror.
///
/// The station file rotates by local day (<c>EVENTS_yyyyMMdd.jsonl</c>) and records the
/// things that must survive a restart: link transitions, commands, mode/state changes,
/// alarms and session boundaries. While a flight session is active the same events are
/// also appended to <c>&lt;session&gt;\events.jsonl</c>, so a session folder can be handed
/// to another operator as a self-contained record.
///
/// I/O is best-effort: a full or read-only disk never takes the telemetry pipeline down;
/// the reason is exposed through <see cref="LastError"/>.
/// </summary>
public sealed class FlightEventRecorder : IDisposable
{
    public const string SessionFileName = "events.jsonl";
    public const string StationFilePrefix = "EVENTS_";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    private StreamWriter? _stationWriter;
    private DateOnly? _stationDate;
    private StreamWriter? _sessionWriter;
    private string? _sessionDirectory;
    private bool _disposed;

    public FlightEventRecorder(string? directory = null, Func<DateTimeOffset>? clock = null)
    {
        DirectoryPath = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(AppContext.BaseDirectory, "LogDataFile", "Events")
            : directory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>Folder that holds the daily station logs.</summary>
    public string DirectoryPath { get; }

    /// <summary>Session folder currently receiving a mirror, or null outside a flight.</summary>
    public string? SessionDirectory
    {
        get
        {
            lock (_gate)
            {
                return _sessionDirectory;
            }
        }
    }

    public bool IsSessionActive
    {
        get
        {
            lock (_gate)
            {
                return _sessionWriter is not null;
            }
        }
    }

    /// <summary>Last I/O failure; null after a successful write.</summary>
    public string? LastError { get; private set; }

    /// <summary>Raised after an event was handed to the writers (on the caller's thread).</summary>
    public event EventHandler<FlightEvent>? Written;

    /// <summary>Opens the session mirror. Safe to call when one is already open.</summary>
    public bool StartSession(string directory)
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Event recorder is disposed.");

            if (string.IsNullOrWhiteSpace(directory))
                return Fail("No session folder for the event log.");

            try
            {
                EndSessionLocked();

                Directory.CreateDirectory(directory);
                string path = Path.Combine(directory, SessionFileName);
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                _sessionWriter = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };
                _sessionDirectory = directory;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                _sessionWriter = null;
                _sessionDirectory = null;
                return Fail($"Cannot open the session event log: {ex.Message}");
            }
        }
    }

    /// <summary>Closes the session mirror; the station log keeps running.</summary>
    public void EndSession()
    {
        lock (_gate)
        {
            EndSessionLocked();
        }
    }

    /// <summary>Appends one event to the station log and, while recording, the session mirror.</summary>
    public bool Write(
        FlightEventKind kind,
        FlightEventSeverity severity,
        string message,
        string? detail = null,
        string source = "station")
        => Write(new FlightEvent
        {
            At = _clock(),
            Kind = kind,
            Severity = severity,
            Message = message ?? string.Empty,
            Detail = string.IsNullOrWhiteSpace(detail) ? null : detail,
            Source = string.IsNullOrWhiteSpace(source) ? "station" : source,
        });

    /// <summary>Appends a prepared event; false only when both sinks rejected it.</summary>
    public bool Write(FlightEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        bool stationOk = true;
        bool sessionOk = true;

        lock (_gate)
        {
            if (_disposed)
                return Fail("Event recorder is disposed.");

            try
            {
                WriteStationLocked(entry);
            }
            catch (Exception ex)
            {
                stationOk = false;
                Fail($"Cannot write the station event log: {ex.Message}");
            }

            if (_sessionWriter is not null)
            {
                try
                {
                    _sessionWriter.WriteLine(JsonSerializer.Serialize(entry, JsonOptions));
                }
                catch (Exception ex)
                {
                    sessionOk = false;
                    Fail($"Cannot write the session event log: {ex.Message}");
                }
            }
        }

        try
        {
            Written?.Invoke(this, entry);
        }
        catch
        {
            // A subscriber must never break the telemetry pipeline.
        }

        return stationOk && sessionOk;
    }

    /// <summary>Reads up to <paramref name="max"/> valid events from one JSONL file.</summary>
    public static IReadOnlyList<FlightEvent> Read(string path, int max = 1000)
    {
        if (string.IsNullOrWhiteSpace(path) || max <= 0 || !File.Exists(path))
            return Array.Empty<FlightEvent>();

        var events = new List<FlightEvent>();

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    FlightEvent? entry = JsonSerializer.Deserialize<FlightEvent>(line, ReadOptions);
                    if (entry is not null)
                        events.Add(entry);
                }
                catch (JsonException)
                {
                    // A torn final line from a crash must not hide the rest of the file.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<FlightEvent>();
        }

        return events.Count <= max
            ? events
            : events.GetRange(events.Count - max, max);
    }

    /// <summary>Reads the newest daily station file under <paramref name="directory"/>.</summary>
    public static IReadOnlyList<FlightEvent> ReadLatestStation(string directory, int max = 1000)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Array.Empty<FlightEvent>();

        try
        {
            string? latest = Directory
                .EnumerateFiles(directory, StationFilePrefix + "*.jsonl")
                .OrderByDescending(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

            return latest is null ? Array.Empty<FlightEvent>() : Read(latest, max);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<FlightEvent>();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            EndSessionLocked();

            try
            {
                _stationWriter?.Flush();
                _stationWriter?.Dispose();
            }
            catch
            {
                // Closing is best-effort.
            }

            _stationWriter = null;
            _stationDate = null;
        }
    }

    private void WriteStationLocked(FlightEvent entry)
    {
        DateOnly date = DateOnly.FromDateTime(entry.At.ToLocalTime().DateTime);
        if (!Directory.Exists(DirectoryPath))
            Directory.CreateDirectory(DirectoryPath);

        if (_stationWriter is null || _stationDate != date)
        {
            _stationWriter?.Dispose();
            string path = Path.Combine(
                DirectoryPath,
                StationFilePrefix + date.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".jsonl");
            var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _stationWriter = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
            {
                AutoFlush = true,
            };
            _stationDate = date;
        }

        _stationWriter.WriteLine(JsonSerializer.Serialize(entry, JsonOptions));
        LastError = null;
    }

    private void EndSessionLocked()
    {
        try
        {
            _sessionWriter?.Flush();
            _sessionWriter?.Dispose();
        }
        catch
        {
            // Closing is best-effort.
        }

        _sessionWriter = null;
        _sessionDirectory = null;
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
