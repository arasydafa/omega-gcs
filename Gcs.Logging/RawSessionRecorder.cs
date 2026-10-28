using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Gcs.Logging;

/// <summary>Origin of one raw capture line.</summary>
public enum RawLineKind
{
    Rx,
    Tx,
    Replay,
    Fault,
}

/// <summary>
/// Optional JSONL recorder for the link console: every line that crosses the station is
/// written with a UTC timestamp and its origin, one JSON object per line. Unlike the
/// telemetry CSV logs this is not tied to a mission profile or a payload topology; it is
/// the "what did the wire actually say" transcript used to diagnose a link or replay.
///
/// Files rotate per capture: RAW_&lt;team&gt;_yyyyMMdd_HHmmss.jsonl (or
/// RAW_yyyyMMdd_HHmmss.jsonl for a team-less station). Writes are guarded so a full disk
/// or a closed file can never take the pipeline down.
/// </summary>
public sealed class RawSessionRecorder : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly object _gate = new();
    private readonly string _directory;
    private readonly Func<DateTimeOffset> _clock;

    private StreamWriter? _writer;
    private bool _disposed;

    public RawSessionRecorder(string? directory = null, int? teamId = null, Func<DateTimeOffset>? clock = null)
    {
        _directory = string.IsNullOrWhiteSpace(directory)
            ? Path.Combine(AppContext.BaseDirectory, "LogDataFile", "Raw")
            : directory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        TeamId = teamId;
    }

    /// <summary>Team segment of the next file name; null means a team-less station.</summary>
    public int? TeamId { get; set; }

    public string DirectoryPath => _directory;

    /// <summary>Path of the open capture, or the last one written.</summary>
    public string? CurrentPath { get; private set; }

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _writer is not null;
            }
        }
    }

    /// <summary>Data lines written in the current capture (the start marker is not counted).</summary>
    public long LinesWritten { get; private set; }

    /// <summary>Last I/O failure, surfaced instead of thrown.</summary>
    public string? LastError { get; private set; }

    /// <summary>Opens a new capture file. False with <see cref="LastError"/> on I/O failure.</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Raw recorder is disposed.");

            if (_writer is not null)
                return true;

            try
            {
                Directory.CreateDirectory(_directory);

                string path = UniquePath();
                var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                _writer = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };
                CurrentPath = path;
                LinesWritten = 0;
                LastError = null;

                WriteLocked("session", "capture started");
                return true;
            }
            catch (Exception ex)
            {
                _writer?.Dispose();
                _writer = null;
                return Fail($"Cannot start raw capture: {ex.Message}");
            }
        }
    }

    /// <summary>Flushes and closes the capture. Safe to call when no capture is open.</summary>
    public bool Stop()
    {
        lock (_gate)
        {
            if (_writer is null)
                return true;

            try
            {
                _writer.Flush();
                _writer.Dispose();
                _writer = null;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                _writer = null;
                return Fail($"Cannot stop raw capture: {ex.Message}");
            }
        }
    }

    /// <summary>Appends one line; false when no capture is open or the write failed.</summary>
    public bool Write(RawLineKind kind, string text)
    {
        lock (_gate)
        {
            if (_writer is null)
                return false;

            try
            {
                WriteLocked(kind.ToString().ToLowerInvariant(), text);
                LinesWritten++;
                return true;
            }
            catch (Exception ex)
            {
                return Fail($"Cannot write raw capture: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            _disposed = true;
            try
            {
                _writer?.Flush();
                _writer?.Dispose();
            }
            catch
            {
                // Closing is best-effort.
            }

            _writer = null;
        }
    }

    private void WriteLocked(string kind, string text)
    {
        var line = new RawCaptureLine(_clock(), kind, text);
        _writer!.WriteLine(JsonSerializer.Serialize(line, JsonOptions));
    }

    private string UniquePath()
    {
        string stamp = _clock().ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string name = TeamId is int team
            ? $"RAW_{team.ToString(CultureInfo.InvariantCulture)}_{stamp}.jsonl"
            : $"RAW_{stamp}.jsonl";

        string path = Path.Combine(_directory, name);
        for (int i = 2; File.Exists(path); i++)
        {
            string suffix = $"_{i.ToString(CultureInfo.InvariantCulture)}";
            path = Path.Combine(_directory,
                Path.GetFileNameWithoutExtension(name) + suffix + Path.GetExtension(name));
        }

        return path;
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }

    private sealed record RawCaptureLine(DateTimeOffset At, string Kind, string Text);
}
