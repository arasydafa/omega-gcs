using System.Globalization;
using Gcs.Core.Models;

namespace Gcs.Logging;

/// <summary>
/// Writes the flight logs as CSV: the container log plus one log per payload block the
/// mission profile declares (legacy parity: FLIGHT_&lt;team&gt;_C / _SP1 / _SP2).
///
/// File names, headers and row layout are byte-compatible with the legacy WinForms GUI
/// (Form1.cs LogData*_OnValueChanged / WriteLog*): append mode, Windows-1252, a header on
/// every start and a trailing comma before the line break.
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

    private bool _disposed;

    public TelemetryCsvLogger(CsvLogOptions? options = null)
        => Options = options ?? new CsvLogOptions();

    public CsvLogOptions Options { get; }

    /// <summary>Last failure (I/O or encoding), surfaced instead of thrown.</summary>
    public string? LastError { get; private set; }

    public bool IsEnabled(CsvLogKind kind)
    {
        lock (_gate)
        {
            return _writers.ContainsKey(kind);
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
                return _writers.Keys.ToArray();
            }
        }
    }

    public string FilePath(CsvLogKind kind) => Options.FilePath(kind);

    /// <summary>Opens (or appends to) the log and writes the header, exactly like toggling the switch on.</summary>
    public bool Start(CsvLogKind kind)
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Logger is disposed.");

            if (_writers.ContainsKey(kind))
                return true;

            try
            {
                Directory.CreateDirectory(Options.Directory);

                string path = Options.FilePath(kind);
                var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                var writer = new StreamWriter(stream, Options.Encoding) { AutoFlush = true };
                writer.Write(HeaderFor(kind));

                _writers[kind] = writer;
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
        WriteContainer(packet.Container);

        for (int i = 0; i < packet.Payloads.Count; i++)
            WritePayload(CsvLogKind.Payload(i), packet.Payloads[i]);
    }

    public void WriteContainer(ContainerTelemetry c)
    {
        WriteRow(CsvLogKind.Container, new[]
        {
            Text(c.TeamId), c.MissionTime, Text(c.PacketCount), c.PacketType,
            c.Mode, c.Sp1Released, c.Sp2Released, Text(c.Altitude), Text(c.Temperature),
            Text(c.Voltage), c.GpsTime, Text(c.Latitude), Text(c.Longitude),
            Text(c.GpsAltitude), Text(c.GpsSatellites), c.SoftwareState,
            Text(c.Sp1PacketCount), Text(c.Sp2PacketCount), c.CmdEcho,
        });
    }

    public void WritePayload(CsvLogKind kind, PayloadTelemetry payload)
    {
        if (kind.IsContainer)
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Use CsvLogKind.Container for container rows.");

        WriteRow(kind, new[]
        {
            Text(payload.TeamId), payload.MissionTime, Text(payload.PacketCount), payload.PacketType,
            Text(payload.Altitude), Text(payload.Temperature), Text(payload.RotationRate),
        });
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
            _disposed = true;
        }
    }

    private static string HeaderFor(CsvLogKind kind)
        => kind.IsContainer ? ContainerHeader : PayloadHeader;

    private void WriteRow(CsvLogKind kind, string[] values)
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
            }
            catch (Exception ex)
            {
                Fail($"Cannot write {kind} row: {ex.Message}");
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
