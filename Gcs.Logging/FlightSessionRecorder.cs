using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Gcs.Core.Geo;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Storage;

namespace Gcs.Logging;

/// <summary>Metadata captured when a flight session starts.</summary>
public sealed record FlightSessionOptions
{
    public string Directory { get; init; } = GcsDataPaths.SessionsDirectory;
    public int? TeamId { get; init; }
    public string TeamName { get; init; } = string.Empty;
    public string ProfileName { get; init; } = string.Empty;
    public string ProfilePath { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public string OperatorName { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
}

/// <summary>On-disk summary of one flight session (session.json).</summary>
public sealed record FlightSessionManifest
{
    public int SchemaVersion { get; init; } = 1;
    public string Id { get; init; } = string.Empty;
    public string Status { get; init; } = "active";
    public DateTimeOffset StartedAt { get; init; }
    public DateTimeOffset? EndedAt { get; init; }
    public int? TeamId { get; init; }
    public string TeamName { get; init; } = string.Empty;
    public string ProfileName { get; init; } = string.Empty;
    public string ProfilePath { get; init; } = string.Empty;
    public string AppVersion { get; init; } = string.Empty;
    public string OperatorName { get; init; } = string.Empty;
    public string Notes { get; init; } = string.Empty;
    public long Frames { get; init; }
    public long Rejected { get; init; }
    public long TrackPoints { get; init; }
    public double DistanceMeters { get; init; }
    public double? MinAltitude { get; init; }
    public double? MaxAltitude { get; init; }
    public int? MinSatellites { get; init; }
    public int? MaxSatellites { get; init; }
    public double? LastLatitude { get; init; }
    public double? LastLongitude { get; init; }
    public string LastMode { get; init; } = string.Empty;
    public string LastSoftwareState { get; init; } = string.Empty;
    public string? LastError { get; init; }
}

/// <summary>A loaded session folder, ready for the logbook and exports.</summary>
public sealed record FlightSessionEntry(string DirectoryPath, FlightSessionManifest Manifest)
{
    public const string ManifestFileName = "session.json";
    public const string TrackFileName = "track.csv";
    public const string FramesFileName = "frames.jsonl";
    public const string EventsFileName = "events.jsonl";

    public string Id => string.IsNullOrWhiteSpace(Manifest.Id)
        ? Path.GetFileName(DirectoryPath)
        : Manifest.Id;

    public string TrackPath => Path.Combine(DirectoryPath, TrackFileName);

    public string FramesPath => Path.Combine(DirectoryPath, FramesFileName);

    public string EventsPath => Path.Combine(DirectoryPath, EventsFileName);

    public string ManifestPath => Path.Combine(DirectoryPath, ManifestFileName);

    public string StartedText => Manifest.StartedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    public string EndedText => Manifest.EndedAt is { } ended
        ? ended.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
        : "—";

    /// <summary>
    /// Recorded duration. An interrupted session has no end time, and guessing one from
    /// the current clock would make the logbook entry grow while the station is idle.
    /// </summary>
    public string DurationText
    {
        get
        {
            if (Manifest.EndedAt is not { } end)
                return "—";

            TimeSpan duration = end - Manifest.StartedAt;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;

            return duration.TotalHours >= 1
                ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
                : $"{duration.Minutes:00}:{duration.Seconds:00}";
        }
    }

    public string StatusText => Manifest.Status switch
    {
        "completed" => "COMPLETE",
        "active" => "INTERRUPTED",
        _ => Manifest.Status.ToUpperInvariant(),
    };

    /// <summary>True when the session was closed cleanly; drives the success/warning tone.</summary>
    public bool IsComplete => Manifest.Status == "completed";

    public string TeamText => Manifest.TeamId is int team
        ? (string.IsNullOrWhiteSpace(Manifest.TeamName) ? team.ToString(CultureInfo.InvariantCulture) : $"{team} · {Manifest.TeamName}")
        : (string.IsNullOrWhiteSpace(Manifest.TeamName) ? "Team-less" : Manifest.TeamName);

    public string ProfileText => string.IsNullOrWhiteSpace(Manifest.ProfileName)
        ? "Legacy profile"
        : Manifest.ProfileName;

    public string OperatorText => string.IsNullOrWhiteSpace(Manifest.OperatorName)
        ? "—"
        : Manifest.OperatorName;

    public string NotesText => string.IsNullOrWhiteSpace(Manifest.Notes)
        ? "—"
        : Manifest.Notes;

    public string FramesText => Manifest.Frames.ToString("N0", CultureInfo.InvariantCulture);

    public string RejectsText => Manifest.Rejected.ToString("N0", CultureInfo.InvariantCulture);

    public string TrackPointsText => Manifest.TrackPoints.ToString("N0", CultureInfo.InvariantCulture);

    public string DistanceText => $"{Manifest.DistanceMeters:N0} m";

    public string AltitudeText => Manifest.MinAltitude is double min && Manifest.MaxAltitude is double max
        ? $"{min:N0} – {max:N0} m"
        : "—";

    public string SatellitesText => Manifest.MinSatellites is int minSat && Manifest.MaxSatellites is int maxSat
        ? $"{minSat} – {maxSat}"
        : "—";

    public string LastPositionText => Manifest.LastLatitude is double lat && Manifest.LastLongitude is double lon
        ? string.Create(CultureInfo.InvariantCulture, $"{lat:0.00000}, {lon:0.00000}")
        : "—";

    public string LastModeText => string.IsNullOrWhiteSpace(Manifest.LastMode) ? "—" : Manifest.LastMode;

    public string LastStateText => string.IsNullOrWhiteSpace(Manifest.LastSoftwareState) ? "—" : Manifest.LastSoftwareState;
}

/// <summary>One timestamped raw wire line recorded during a flight session.</summary>
public sealed record SessionFrame(DateTimeOffset At, string Line);

/// <summary>One GPS fix from a session track, ready for review UI and charts.</summary>
public sealed record SessionTrackPoint(
    DateTimeOffset At,
    double Latitude,
    double Longitude,
    double Altitude,
    int PacketCount,
    string Mode,
    int Satellites,
    string SoftwareState,
    double Voltage,
    double Temperature);

/// <summary>
/// Records one flight session: a profile-snapshotted manifest plus a track CSV for the
/// valid GPS fixes. It is deliberately independent of the CSV telemetry logs: those are
/// per-container/payload and append forever, while a session is one operator-started
/// window with a summary and a portable track.
/// </summary>
public sealed class FlightSessionRecorder : IDisposable
{
    public const string TrackHeader = "Timestamp,Latitude,Longitude,Altitude,PacketCount,Mode,Satellites,SoftwareState,Voltage,Temperature";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private static readonly JsonSerializerOptions FrameWriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;

    private StreamWriter? _track;
    private StreamWriter? _frames;
    private FlightSessionManifest? _manifest;
    private string? _directory;
    private double? _lastLatitude;
    private double? _lastLongitude;
    private double _distance;
    private int _pendingWrites;
    private bool _disposed;

    public FlightSessionRecorder(string? directory = null, Func<DateTimeOffset>? clock = null)
    {
        DefaultDirectory = string.IsNullOrWhiteSpace(directory)
            ? GcsDataPaths.SessionsDirectory
            : directory;
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string DefaultDirectory { get; }

    public bool IsRecording
    {
        get
        {
            lock (_gate)
            {
                return _track is not null;
            }
        }
    }

    public FlightSessionManifest? ActiveManifest
    {
        get
        {
            lock (_gate)
            {
                return _track is null ? null : _manifest;
            }
        }
    }

    public string? CurrentDirectory
    {
        get
        {
            lock (_gate)
            {
                return _directory;
            }
        }
    }

    public string? LastError { get; private set; }

    /// <summary>Starts a new session folder and writes the active manifest.</summary>
    public bool Start(FlightSessionOptions? options = null)
    {
        lock (_gate)
        {
            if (_disposed)
                return Fail("Session recorder is disposed.");

            if (_track is not null)
                return true;

            options ??= new FlightSessionOptions { Directory = DefaultDirectory };

            try
            {
                Directory.CreateDirectory(options.Directory);

                string id = UniqueId(options.Directory);
                string directory = Path.Combine(options.Directory, id);
                Directory.CreateDirectory(directory);

                string trackPath = Path.Combine(directory, FlightSessionEntry.TrackFileName);
                var stream = new FileStream(trackPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                _track = new StreamWriter(stream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };
                _track.WriteLine(TrackHeader);

                string framesPath = Path.Combine(directory, FlightSessionEntry.FramesFileName);
                var frameStream = new FileStream(framesPath, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite);
                _frames = new StreamWriter(frameStream, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
                {
                    AutoFlush = true,
                };

                _directory = directory;
                _lastLatitude = null;
                _lastLongitude = null;
                _distance = 0;
                _pendingWrites = 0;
                _manifest = new FlightSessionManifest
                {
                    Id = id,
                    Status = "active",
                    StartedAt = _clock(),
                    TeamId = options.TeamId,
                    TeamName = options.TeamName,
                    ProfileName = options.ProfileName,
                    ProfilePath = options.ProfilePath,
                    AppVersion = options.AppVersion,
                    OperatorName = options.OperatorName,
                    Notes = options.Notes,
                };

                WriteManifestLocked();
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                _track?.Dispose();
                _frames?.Dispose();
                _track = null;
                _frames = null;
                _manifest = null;
                _directory = null;
                return Fail($"Cannot start flight session: {ex.Message}");
            }
        }
    }

    /// <summary>Adds one accepted live frame to the session counters and track.</summary>
    public bool Record(TelemetryPacket packet)
    {
        lock (_gate)
        {
            if (_track is null || _manifest is null)
                return false;

            try
            {
                ContainerTelemetry c = packet.Container;

                // The full wire line is what makes a session replayable: the track CSV
                // only carries the GPS fixes, not the telemetry the charts need.
                if (!string.IsNullOrWhiteSpace(packet.RawLine))
                {
                    _frames?.WriteLine(JsonSerializer.Serialize(
                        new SessionFrame(packet.ReceivedAt, packet.RawLine),
                        FrameWriteOptions));
                }

                // Every frame is saved for replay. The summary describes the primary
                // source, the track whichever source reports a position.
                _manifest = _manifest with { Frames = _manifest.Frames + 1 };

                double? minAltitude = !packet.IsPrimary || !packet.Has(FieldRoles.Altitude) ? _manifest.MinAltitude
                    : _manifest.MinAltitude is double min ? Math.Min(min, c.Altitude) : c.Altitude;
                double? maxAltitude = !packet.IsPrimary || !packet.Has(FieldRoles.Altitude) ? _manifest.MaxAltitude
                    : _manifest.MaxAltitude is double max ? Math.Max(max, c.Altitude) : c.Altitude;
                int? minSatellites = !packet.SuppliesPosition || !packet.Has(FieldRoles.Satellites) ? _manifest.MinSatellites
                    : _manifest.MinSatellites is int minSat ? Math.Min(minSat, c.GpsSatellites) : c.GpsSatellites;
                int? maxSatellites = !packet.SuppliesPosition || !packet.Has(FieldRoles.Satellites) ? _manifest.MaxSatellites
                    : _manifest.MaxSatellites is int maxSat ? Math.Max(maxSat, c.GpsSatellites) : c.GpsSatellites;

                _manifest = _manifest with
                {
                    MinAltitude = minAltitude,
                    MaxAltitude = maxAltitude,
                    MinSatellites = minSatellites,
                    MaxSatellites = maxSatellites,
                    LastMode = packet.IsPrimary && packet.Has(FieldRoles.Mode) ? c.Mode : _manifest.LastMode,
                    LastSoftwareState = packet.IsPrimary && packet.Has(FieldRoles.State)
                        ? c.SoftwareState : _manifest.LastSoftwareState,
                };

                if (packet.SuppliesPosition && HasUsableFix(c))
                {
                    if (_lastLatitude is double previousLat && _lastLongitude is double previousLon)
                        _distance += GeoDistance.HaversineMetres(previousLat, previousLon, c.Latitude, c.Longitude);

                    _lastLatitude = c.Latitude;
                    _lastLongitude = c.Longitude;

                    _manifest = _manifest with
                    {
                        TrackPoints = _manifest.TrackPoints + 1,
                        DistanceMeters = _distance,
                        LastLatitude = c.Latitude,
                        LastLongitude = c.Longitude,
                    };

                    _track.WriteLine(string.Join(',',
                        packet.ReceivedAt.ToString("O", CultureInfo.InvariantCulture),
                        c.Latitude.ToString("R", CultureInfo.InvariantCulture),
                        c.Longitude.ToString("R", CultureInfo.InvariantCulture),
                        packet.Has(FieldRoles.Altitude) ? c.Altitude.ToString("R", CultureInfo.InvariantCulture) : "",
                        packet.Has(FieldRoles.PacketCount) ? c.PacketCount.ToString(CultureInfo.InvariantCulture) : "",
                        Sanitize(c.Mode),
                        packet.Has(FieldRoles.Satellites) ? c.GpsSatellites.ToString(CultureInfo.InvariantCulture) : "",
                        Sanitize(c.SoftwareState),
                        packet.Has(FieldRoles.Voltage) ? c.Voltage.ToString("R", CultureInfo.InvariantCulture) : "",
                        packet.Has(FieldRoles.Temperature) ? c.Temperature.ToString("R", CultureInfo.InvariantCulture) : ""));
                }

                if (++_pendingWrites >= 25)
                    WriteManifestLocked();

                return true;
            }
            catch (Exception ex)
            {
                return Fail($"Cannot record session frame: {ex.Message}");
            }
        }
    }

    /// <summary>Counts a rejected link frame without adding a track point.</summary>
    public void RecordReject()
    {
        lock (_gate)
        {
            if (_track is null || _manifest is null)
                return;

            _manifest = _manifest with { Rejected = _manifest.Rejected + 1 };
            if (++_pendingWrites >= 25)
                WriteManifestLocked();
        }
    }

    /// <summary>Closes the session, stamps the end time and writes the final manifest.</summary>
    public FlightSessionManifest? Stop()
    {
        lock (_gate)
        {
            if (_track is null || _manifest is null)
                return null;

            try
            {
                _frames?.Flush();
                _frames?.Dispose();
                _frames = null;

                _track.Flush();
                _track.Dispose();
                _track = null;

                _manifest = _manifest with
                {
                    Status = "completed",
                    EndedAt = _clock(),
                    LastError = LastError,
                };

                WriteManifestLocked();
                return _manifest;
            }
            catch (Exception ex)
            {
                Fail($"Cannot stop flight session: {ex.Message}");
                return _manifest;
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
                if (_frames is not null)
                {
                    _frames.Flush();
                    _frames.Dispose();
                    _frames = null;
                }

                if (_track is not null && _manifest is not null)
                {
                    _track.Flush();
                    _track.Dispose();
                    _track = null;

                    _manifest = _manifest with
                    {
                        Status = "completed",
                        EndedAt = _clock(),
                        LastError = LastError,
                    };

                    WriteManifestLocked();
                }
            }
            catch
            {
                // Closing is best-effort.
            }

            _track = null;
            _frames = null;
        }
    }

    /// <summary>Reads every session folder under <paramref name="directory"/>, newest first.</summary>
    public static IReadOnlyList<FlightSessionEntry> LoadSessions(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            return Array.Empty<FlightSessionEntry>();

        var sessions = new List<FlightSessionEntry>();

        foreach (string folder in Directory.EnumerateDirectories(directory, "SESSION_*"))
        {
            string manifestPath = Path.Combine(folder, FlightSessionEntry.ManifestFileName);
            if (!File.Exists(manifestPath))
                continue;

            try
            {
                FlightSessionManifest? manifest = JsonSerializer.Deserialize<FlightSessionManifest>(
                    File.ReadAllText(manifestPath), ReadOptions);

                if (manifest is null)
                    continue;

                if (string.IsNullOrWhiteSpace(manifest.Id))
                    manifest = manifest with { Id = Path.GetFileName(folder) };

                sessions.Add(new FlightSessionEntry(folder, manifest));
            }
            catch
            {
                // A partially written or hand-edited session must not hide the rest.
            }
        }

        return sessions
            .OrderByDescending(session => session.Manifest.StartedAt)
            .ToArray();
    }

    /// <summary>Reads the timestamped raw frame log; empty with <paramref name="error"/> on failure.</summary>
    public static IReadOnlyList<SessionFrame> LoadFrames(string path, out string? error)
    {
        error = null;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            error = "The session has no frame log.";
            return Array.Empty<SessionFrame>();
        }

        var frames = new List<SessionFrame>();

        try
        {
            foreach (string line in File.ReadLines(path))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                try
                {
                    SessionFrame? frame = JsonSerializer.Deserialize<SessionFrame>(line, ReadOptions);
                    if (frame is not null && !string.IsNullOrWhiteSpace(frame.Line))
                        frames.Add(frame);
                }
                catch (JsonException)
                {
                    // One torn line must not hide the rest of the flight.
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return Array.Empty<SessionFrame>();
        }

        if (frames.Count == 0)
        {
            error = "The session frame log is empty.";
            return Array.Empty<SessionFrame>();
        }

        return frames;
    }

    /// <summary>Reads the GPS track CSV without requiring a manifest.</summary>
    public static IReadOnlyList<SessionTrackPoint> ReadTrack(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Array.Empty<SessionTrackPoint>();

        var points = new List<SessionTrackPoint>();

        try
        {
            foreach (string line in File.ReadLines(path).Skip(1))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] cells = line.Split(',');
                if (cells.Length < 8)
                    continue;

                if (!TryParseUtc(cells[0], out DateTimeOffset at)
                    || !double.TryParse(cells[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double latitude)
                    || !double.TryParse(cells[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double longitude))
                {
                    continue;
                }

                // A source may report a position without an altitude.
                _ = double.TryParse(cells[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double altitude);

                _ = int.TryParse(cells[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out int packets);
                _ = int.TryParse(cells[6], NumberStyles.Integer, CultureInfo.InvariantCulture, out int satellites);
                double voltage = 0;
                double temperature = 0;
                if (cells.Length > 8)
                    _ = double.TryParse(cells[8], NumberStyles.Float, CultureInfo.InvariantCulture, out voltage);
                if (cells.Length > 9)
                    _ = double.TryParse(cells[9], NumberStyles.Float, CultureInfo.InvariantCulture, out temperature);

                points.Add(new SessionTrackPoint(
                    at,
                    latitude,
                    longitude,
                    altitude,
                    packets,
                    cells[5],
                    satellites,
                    cells[7],
                    voltage,
                    temperature));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<SessionTrackPoint>();
        }

        return points;
    }

    /// <summary>
    /// Deletes a saved session folder. Only folders named SESSION_* are accepted, so a
    /// caller can never turn this into an arbitrary recursive delete.
    /// </summary>
    public static bool DeleteSession(FlightSessionEntry session, out string? error)
    {
        string name = Path.GetFileName(session.DirectoryPath);
        if (!name.StartsWith("SESSION_", StringComparison.Ordinal))
        {
            error = "Refusing to delete a folder that is not a recorded session.";
            return false;
        }

        try
        {
            if (!Directory.Exists(session.DirectoryPath))
            {
                error = "The session folder no longer exists.";
                return false;
            }

            Directory.Delete(session.DirectoryPath, recursive: true);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Rewrites a saved manifest with operator notes. The write is temp-file + replace so
    /// a crash cannot leave a half-written session record.
    /// </summary>
    public static bool UpdateNotes(FlightSessionEntry session, string notes, out string? error)
    {
        try
        {
            FlightSessionManifest updated = session.Manifest with
            {
                Notes = (notes ?? string.Empty).Trim(),
            };

            string path = session.ManifestPath;
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(updated, JsonOptions));
            File.Move(temp, path, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Zips a complete session folder (manifest, track, frames, events and notes) for
    /// handoff. The destination may not be inside the session folder itself.
    /// </summary>
    public static bool ExportBundle(FlightSessionEntry session, string path, out string? error)
    {
        try
        {
            if (!Directory.Exists(session.DirectoryPath))
            {
                error = "The session folder no longer exists.";
                return false;
            }

            string destination = Path.GetFullPath(path);
            string source = Path.GetFullPath(session.DirectoryPath)
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            if (destination.StartsWith(source, StringComparison.OrdinalIgnoreCase))
            {
                error = "Choose a destination outside the session folder.";
                return false;
            }

            EnsureParent(path);
            if (File.Exists(path))
                File.Delete(path);

            ZipFile.CreateFromDirectory(
                session.DirectoryPath,
                path,
                CompressionLevel.Optimal,
                includeBaseDirectory: false);

            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Writes a human-readable Markdown summary; false with <paramref name="error"/> on failure.</summary>
    public static bool ExportSummary(FlightSessionEntry session, string path, out string? error)    {
        try
        {
            FlightSessionManifest m = session.Manifest;
            var text = new StringBuilder();

            text.AppendLine($"# Flight session {session.Id}");
            text.AppendLine();
            text.AppendLine("| Field | Value |");
            text.AppendLine("| --- | --- |");
            text.AppendLine($"| Status | {session.StatusText} |");
            text.AppendLine($"| Started | {session.StartedText} |");
            text.AppendLine($"| Ended | {session.EndedText} |");
            text.AppendLine($"| Duration | {session.DurationText} |");
            text.AppendLine($"| Team | {session.TeamText} |");
            text.AppendLine($"| Profile | {session.ProfileText} |");
            text.AppendLine($"| Operator | {session.OperatorText} |");
            text.AppendLine($"| Notes | {Cell(m.Notes)} |");
            text.AppendLine($"| Frames | {session.FramesText} |");
            text.AppendLine($"| Rejected | {session.RejectsText} |");
            text.AppendLine($"| Track points | {session.TrackPointsText} |");
            text.AppendLine($"| Distance | {session.DistanceText} |");
            text.AppendLine($"| Altitude | {session.AltitudeText} |");
            text.AppendLine($"| Satellites | {session.SatellitesText} |");
            text.AppendLine($"| Last position | {session.LastPositionText} |");
            text.AppendLine($"| Last mode | {session.LastModeText} |");
            text.AppendLine($"| Last software state | {session.LastStateText} |");
            text.AppendLine($"| App version | {m.AppVersion} |");
            text.AppendLine($"| Track file | {FlightSessionEntry.TrackFileName} |");

            EnsureParent(path);
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    /// <summary>Writes the recorded fixes as a standard GPX 1.1 track.</summary>
    public static bool ExportTrackGpx(FlightSessionEntry session, string path, out string? error)
    {
        try
        {
            if (!File.Exists(session.TrackPath))
            {
                error = "The session has no track.csv.";
                return false;
            }

            XNamespace ns = "http://www.topografix.com/GPX/1/1";
            var points = new List<XElement>();

            foreach (string line in File.ReadLines(session.TrackPath).Skip(1))
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                string[] cells = line.Split(',');
                if (cells.Length < 4)
                    continue;

                if (!double.TryParse(cells[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double lat)
                    || !double.TryParse(cells[2], NumberStyles.Float, CultureInfo.InvariantCulture, out double lon))
                {
                    continue;
                }

                var point = new XElement(ns + "trkpt",
                    new XAttribute("lat", lat.ToString("R", CultureInfo.InvariantCulture)),
                    new XAttribute("lon", lon.ToString("R", CultureInfo.InvariantCulture)));

                if (double.TryParse(cells[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double altitude))
                    point.Add(new XElement(ns + "ele", altitude.ToString("R", CultureInfo.InvariantCulture)));

                if (TryParseUtc(cells[0], out DateTimeOffset timestamp))
                    point.Add(new XElement(ns + "time", timestamp.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)));

                points.Add(point);
            }

            if (points.Count == 0)
            {
                error = "The session has no GPS track points.";
                return false;
            }

            var document = new XDocument(
                new XElement(ns + "gpx",
                    new XAttribute("version", "1.1"),
                    new XAttribute("creator", "Omega Ground Control Station"),
                    new XElement(ns + "trk",
                        new XElement(ns + "name", session.Id),
                        new XElement(ns + "trkseg", points))));

            EnsureParent(path);
            document.Save(path);
            error = null;
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private void WriteManifestLocked()
    {
        if (_manifest is null || _directory is null)
            return;

        try
        {
            string path = Path.Combine(_directory, FlightSessionEntry.ManifestFileName);
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(_manifest, JsonOptions));
            File.Move(temp, path, overwrite: true);
            _pendingWrites = 0;
            LastError = null;
        }
        catch (Exception ex)
        {
            Fail($"Cannot write session manifest: {ex.Message}");
        }
    }

    private string UniqueId(string directory)
    {
        string stamp = _clock().ToLocalTime().ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string id = $"SESSION_{stamp}";

        for (int i = 2; Directory.Exists(Path.Combine(directory, id)); i++)
            id = $"SESSION_{stamp}_{i.ToString(CultureInfo.InvariantCulture)}";

        return id;
    }

    private static bool HasUsableFix(ContainerTelemetry c)
        => GeoDistance.HasFix(c.Latitude, c.Longitude)
        && c.Latitude is >= -90 and <= 90
        && c.Longitude is >= -180 and <= 180;

    private static bool TryParseUtc(string text, out DateTimeOffset value)
        => DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out value);

    private static string Sanitize(string value)
        => value.Replace(',', ';').Replace('\r', ' ').Replace('\n', ' ');

    private static string Cell(string? value)
        => (value ?? string.Empty)
            .Replace("|", "\\|")
            .Replace('\r', ' ')
            .Replace('\n', ' ');

    private static void EnsureParent(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(parent))
            Directory.CreateDirectory(parent);
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
