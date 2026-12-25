using System.Globalization;
using System.Text;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;

namespace Gcs.Logging;

/// <summary>
/// Writes the flight logs as CSV: the container log plus one log per payload block the
/// mission profile declares (legacy parity: FLIGHT_&lt;team&gt;_C / _SP1 / _SP2).
///
/// File names, headers and row layout are byte-compatible with the legacy WinForms GUI
/// (Form1.cs LogData*_OnValueChanged / WriteLog*): append mode, Windows-1252, a header on
/// every start and a trailing comma before the line break. Profile-declared custom fields
/// append their own columns after the legacy ones (header and cells in wire order), so a
/// mission with extra firmware columns logs them without any code change.
///
/// Two deliberate improvements over the base: numbers are written with the invariant
/// culture (the base used the current culture, so a tr-TR machine would emit "29,5" and
/// break its own CSV), and every write is guarded so a full disk or a closed file can
/// never take the caller down.
/// </summary>
public sealed class TelemetryCsvLogger : IDisposable
{
    public const string ContainerHeader =
        "Team ID, Mission Time, Packet Count, Packet Type, Mode, SP1 Released, SP2 Released, Altitude, Temperature, " +
        "Voltage, GPS Time, GPS Latitude, GPS Longitude, GPS Altitude, GPS Satellites, " +
        "Software State, SP1 Packet Count, SP2 Packet Count, CMD Echo \n";

    public const string PayloadHeader =
        "Team ID, Mission Time, Packet Count, Packet Type, SP Altitude, SP Temperature, SP Rotation Rate \n";

    private readonly object _gate = new();
    private readonly Dictionary<CsvLogKind, StreamWriter> _writers = new();
    private readonly Dictionary<CsvLogKind, long> _rows = new();

    /// <summary>Column headers appended after the legacy container columns.</summary>
    private readonly string[] _containerColumns;

    /// <summary>Column headers appended after the legacy columns, per payload block.</summary>
    private readonly string[][] _payloadColumns;

    /// <summary>Stream profiles: one file per stream, all under the container switch.</summary>
    private readonly IReadOnlyList<StreamDefinition> _streams;

    private readonly Dictionary<string, StreamWriter> _streamWriters = new(StringComparer.Ordinal);
    private bool _streamsEnabled;

    private bool _disposed;

    public TelemetryCsvLogger(CsvLogOptions? options = null, MissionProfile? profile = null)
    {
        Options = options ?? new CsvLogOptions();

        // Custom columns come from the same profile the parser runs on, so header and
        // row order always agree. A logger without a profile logs the legacy columns only.
        _containerColumns = ColumnHeaders(profile?.CustomContainerFields());
        _streams = profile?.Streams ?? Array.Empty<StreamDefinition>();
        _payloadColumns = profile is null
            ? Array.Empty<string[]>()
            : new string[profile.Payloads.Count][];

        for (int i = 0; profile is not null && i < profile.Payloads.Count; i++)
            _payloadColumns[i] = ColumnHeaders(profile.CustomPayloadFields(i));
    }

    public CsvLogOptions Options { get; private set; }

    /// <summary>Last failure (I/O or encoding), surfaced instead of thrown.</summary>
    public string? LastError { get; private set; }

    private readonly Dictionary<CsvLogKind, string> _writeErrors = new();

    /// <summary>
    /// Why rows are being lost right now, or null. Stays set until every stream that
    /// failed has written a row again or been stopped.
    /// </summary>
    public string? WriteError
    {
        get
        {
            lock (_gate)
            {
                return _writeErrors.Values.FirstOrDefault();
            }
        }
    }

    public bool IsEnabled(CsvLogKind kind)
    {
        lock (_gate)
        {
            return _streams.Count > 0
                ? kind.IsContainer && _streamsEnabled
                : _writers.ContainsKey(kind);
        }
    }

    /// <summary>Rows written since the stream was last started (base resets the counter on toggle).</summary>
    public long RowsWritten(CsvLogKind kind)
    {
        lock (_gate)
        {
            return _rows.TryGetValue(kind, out long count) ? count : 0;
        }
    }

    /// <summary>Snapshot of the streams that are currently open (used to rotate logs onto new file names).</summary>
    public IReadOnlyList<CsvLogKind> EnabledKinds
    {
        get
        {
            lock (_gate)
            {
                return _streamsEnabled ? [CsvLogKind.Container] : _writers.Keys.ToArray();
            }
        }
    }

    public string FilePath(CsvLogKind kind)
        => _streams.Count > 0 ? StreamFilePath(_streams[0]) : Options.FilePath(kind);

    /// <summary>Where the rows of one stream go.</summary>
    public string StreamFilePath(StreamDefinition stream) => StreamFilePath(Options, stream);

    private static string StreamFilePath(CsvLogOptions options, StreamDefinition stream)
        => Path.Combine(options.Directory, stream.ExportFileName(
            options.TeamId?.ToString(CultureInfo.InvariantCulture) ?? options.SessionId));

    /// <summary>Opens (or appends to) the log and writes the header, exactly like toggling the switch on.</summary>
    public bool Start(CsvLogKind kind)
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Logger is disposed.");

            if (_writers.ContainsKey(kind))
                return true;

            // Stream files open on their first frame.
            if (_streams.Count > 0)
            {
                if (kind.IsContainer && !_streamsEnabled)
                {
                    _streamsEnabled = true;
                    _rows[kind] = 0;
                }

                return true;
            }

            try
            {
                _writers[kind] = OpenWriter(Options, kind);
                _rows[kind] = 0;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                return Fail($"Cannot start {kind} log: {ex.Message}");
            }
        }
    }

    /// <summary>Flushes and closes the log, like toggling the switch off.</summary>
    public bool Stop(CsvLogKind kind)
    {
        lock (_gate)
        {
            _writeErrors.Remove(kind);
            if (_streams.Count > 0)
            {
                if (kind.IsContainer)
                {
                    _streamsEnabled = false;
                    CloseStreamWriters();
                }

                return true;
            }

            if (!_writers.Remove(kind, out StreamWriter? writer))
                return true;

            try
            {
                writer.Flush();
                writer.Dispose();
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                return Fail($"Cannot stop {kind} log: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Continues the open logs in another folder, under the same file names. Every new
    /// file is opened before any old one closes, so a folder that cannot be written
    /// leaves logging where it was.
    /// </summary>
    public bool MoveTo(string directory)
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Logger is disposed.");

            if (string.Equals(directory, Options.Directory, StringComparison.OrdinalIgnoreCase))
                return true;

            CsvLogOptions next = Options with { Directory = directory };
            var writers = new Dictionary<CsvLogKind, StreamWriter>();
            var streamWriters = new Dictionary<string, StreamWriter>(StringComparer.Ordinal);

            try
            {
                Directory.CreateDirectory(directory);

                foreach (CsvLogKind kind in _writers.Keys)
                    writers[kind] = OpenWriter(next, kind);

                if (_streamsEnabled)
                {
                    foreach (StreamDefinition stream in _streams)
                        streamWriters[stream.Name] = OpenStreamWriter(next, stream);
                }
            }
            catch (Exception ex)
            {
                foreach (StreamWriter writer in writers.Values.Concat(streamWriters.Values))
                    writer.Dispose();

                return Fail($"Cannot move the logs to {directory}: {ex.Message}");
            }

            foreach (StreamWriter writer in _writers.Values)
            {
                try
                {
                    writer.Dispose();
                }
                catch
                {
                    // The new file is already open; closing the old one is best-effort.
                }
            }

            CloseStreamWriters();
            _writers.Clear();

            foreach ((CsvLogKind kind, StreamWriter writer) in writers)
                _writers[kind] = writer;
            foreach ((string name, StreamWriter writer) in streamWriters)
                _streamWriters[name] = writer;
            foreach (CsvLogKind kind in _rows.Keys.ToArray())
                _rows[kind] = 0;

            Options = next;
            return true;
        }
    }

    private StreamWriter OpenWriter(CsvLogOptions options, CsvLogKind kind)
    {
        Directory.CreateDirectory(options.Directory);
        var stream = new FileStream(
            options.FilePath(kind), FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var writer = new StreamWriter(stream, options.Encoding) { AutoFlush = true };
        writer.Write(HeaderFor(kind));
        return writer;
    }

    private StreamWriter OpenStreamWriter(CsvLogOptions options, StreamDefinition stream)
    {
        Directory.CreateDirectory(options.Directory);
        var names = stream.Fields.ToDictionary(column => column.Index, column => column.Name);
        string header = string.Join(',', Enumerable.Range(0, stream.ExpectedFields)
            .Select(index => EscapeCsv(names.GetValueOrDefault(index, $"COL_{index + 1}"))));

        var file = new FileStream(
            PathMatching(StreamFilePath(options, stream), header),
            FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
        var writer = new StreamWriter(file, options.Encoding) { AutoFlush = true };

        // Appending to an earlier run must not repeat the header mid-file.
        if (file.Length == 0)
            writer.Write(header + "\r\n");

        return writer;
    }

    /// <summary>Opens the container log plus every payload log the options declare.</summary>
    public void StartAll()
    {
        Start(CsvLogKind.Container);

        for (int i = 0; i < Options.PayloadCount; i++)
            Start(CsvLogKind.Payload(i));
    }

    /// <summary>Closes the container log plus every payload log the options declare.</summary>
    public void StopAll()
    {
        Stop(CsvLogKind.Container);

        for (int i = 0; i < Options.PayloadCount; i++)
            Stop(CsvLogKind.Payload(i));
    }

    /// <summary>Writes whichever of the container/payload rows have their log enabled.</summary>
    public void Write(TelemetryPacket packet)
    {
        if (packet.Stream is not null)
        {
            WriteStream(packet);
            return;
        }

        WriteContainer(packet.Container);

        for (int i = 0; i < packet.Payloads.Count; i++)
            WritePayload(CsvLogKind.Payload(i), packet.Payloads[i]);
    }

    public void WriteContainer(ContainerTelemetry c)
    {
        var values = new List<string>(19 + _containerColumns.Length)
        {
            Text(c.TeamId), c.MissionTime, Text(c.PacketCount), c.PacketType,
            c.Mode, c.Sp1Released, c.Sp2Released, Text(c.Altitude), Text(c.Temperature),
            Text(c.Voltage), c.GpsTime, Text(c.Latitude), Text(c.Longitude),
            Text(c.GpsAltitude), Text(c.GpsSatellites), c.SoftwareState,
            Text(c.Sp1PacketCount), Text(c.Sp2PacketCount), c.CmdEcho,
        };

        AppendCustom(values, c.CustomFields, _containerColumns.Length);
        WriteRow(CsvLogKind.Container, values);
    }

    public void WritePayload(CsvLogKind kind, PayloadTelemetry payload)
    {
        if (kind.IsContainer)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Use CsvLogKind.Container for container rows.");

        int columnCount = kind.PayloadIndex >= 0 && kind.PayloadIndex < _payloadColumns.Length
            ? _payloadColumns[kind.PayloadIndex].Length
            : 0;

        var values = new List<string>(7 + columnCount)
        {
            Text(payload.TeamId), payload.MissionTime, Text(payload.PacketCount), payload.PacketType,
            Text(payload.Altitude), Text(payload.Temperature), Text(payload.RotationRate),
        };

        AppendCustom(values, payload.CustomFields, columnCount);
        WriteRow(kind, values);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;

            foreach (StreamWriter writer in _writers.Values)
            {
                try
                {
                    writer.Flush();
                    writer.Dispose();
                }
                catch
                {
                    // Closing is best-effort.
                }
            }

            _writers.Clear();
            CloseStreamWriters();
            _disposed = true;
        }
    }

    private void WriteStream(TelemetryPacket packet)
    {
        lock (_gate)
        {
            if (_disposed || !_streamsEnabled)
                return;

            StreamDefinition? stream = _streams.FirstOrDefault(candidate => candidate.Name == packet.Stream);
            if (stream is null)
                return;

            try
            {
                if (!_streamWriters.TryGetValue(stream.Name, out StreamWriter? writer))
                {
                    writer = OpenStreamWriter(Options, stream);

                    _streamWriters[stream.Name] = writer;
                }

                writer.Write(string.Join(',', packet.RawFields.Select(text => EscapeCsv(text.Trim()))) + "\r\n");
                _rows[CsvLogKind.Container] = _rows.GetValueOrDefault(CsvLogKind.Container) + 1;
                _writeErrors.Remove(CsvLogKind.Container);
            }
            catch (Exception ex)
            {
                LastError = $"Cannot write the {stream.Name} log: {ex.Message}";
                _writeErrors[CsvLogKind.Container] = LastError;
            }
        }
    }

    /// <summary>
    /// The file to append to: <paramref name="path"/>, or a numbered sibling when that
    /// one was written with other columns, so rows never land under the wrong names.
    /// </summary>
    private string PathMatching(string path, string header)
    {
        string candidate = path;

        for (int attempt = 2; File.Exists(candidate) && new FileInfo(candidate).Length > 0; attempt++)
        {
            using var shared = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(shared, Options.Encoding);
            if (reader.ReadLine() == header)
                break;

            candidate = Path.Combine(
                Path.GetDirectoryName(path) ?? string.Empty,
                $"{Path.GetFileNameWithoutExtension(path)}_{attempt}{Path.GetExtension(path)}");
        }

        return candidate;
    }

    private void CloseStreamWriters()
    {
        foreach (StreamWriter writer in _streamWriters.Values)
        {
            try
            {
                writer.Dispose();
            }
            catch
            {
                // Closing is best-effort.
            }
        }

        _streamWriters.Clear();
    }

    private string HeaderFor(CsvLogKind kind)
    {
        if (kind.IsContainer)
            return ComposeHeader(ContainerHeader, _containerColumns);

        string[] columns = kind.PayloadIndex >= 0 && kind.PayloadIndex < _payloadColumns.Length
            ? _payloadColumns[kind.PayloadIndex]
            : Array.Empty<string>();

        return ComposeHeader(PayloadHeader, columns);
    }

    /// <summary>
    /// Appends the custom cells of one frame and pads the row to the declared column
    /// count, so every row of a file stays as wide as its header.
    /// </summary>
    private static void AppendCustom(
        List<string> values,
        IReadOnlyList<CustomFieldValue> custom,
        int headerColumnCount)
    {
        int baseCount = values.Count;

        foreach (CustomFieldValue field in custom)
            values.Add(Cell(field));

        while (values.Count - baseCount < headerColumnCount)
            values.Add(string.Empty);
    }

    private static string Cell(CustomFieldValue field)
        => field.IsNumeric ? Text(field.Number) : EscapeCsv(field.Text);

    /// <summary>Quotes a custom text cell when it carries CSV metacharacters.</summary>
    private static string EscapeCsv(string text)
        => text.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0
            ? "\"" + text.Replace("\"", "\"\"") + "\""
            : text;

    /// <summary>Profile custom fields → column headers (display label, CSV-safe).</summary>
    private static string[] ColumnHeaders(IReadOnlyList<FieldBinding>? bindings)
    {
        if (bindings is null || bindings.Count == 0)
            return Array.Empty<string>();

        var headers = new string[bindings.Count];

        for (int i = 0; i < bindings.Count; i++)
        {
            // Profile validation already rejects commas/line breaks in labels; sanitize
            // once more here so a hand-built profile can never corrupt the file layout.
            headers[i] = bindings[i]
                .DisplayLabel()
                .Replace(',', ';')
                .Replace('\r', ' ')
                .Replace('\n', ' ');
        }

        return headers;
    }

    /// <summary>Base legacy header plus the custom column list; no columns = byte-identical legacy header.</summary>
    private static string ComposeHeader(string baseHeader, string[] columns)
    {
        if (columns.Length == 0)
            return baseHeader;

        var builder = new StringBuilder(baseHeader.TrimEnd('\n', ' '));
        foreach (string column in columns)
            builder.Append(", ").Append(column);
        builder.Append('\n');
        return builder.ToString();
    }

    private void WriteRow(CsvLogKind kind, IReadOnlyList<string> values)
    {
        lock (_gate)
        {
            if (_disposed || !_writers.TryGetValue(kind, out StreamWriter? writer))
                return;

            try
            {
                // Base GUI format: "<v0>,<v1>,...,<v18>,\n" — note the trailing comma.
                writer.Write(string.Join(',', values));
                writer.Write(",\n");
                _rows[kind]++;
                _writeErrors.Remove(kind);
            }
            catch (Exception ex)
            {
                string message = $"Cannot write {kind} row: {ex.Message}";
                _writeErrors[kind] = message;
                Fail(message);
            }
        }
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
}
