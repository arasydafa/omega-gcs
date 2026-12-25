using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Health;
using Gcs.Core.Units;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Flight logbook: one operator-started session at a time, plus the saved sessions on
/// disk. The recorder lives in Gcs.Logging and only sees accepted live-link frames, so a
/// replay review can never inflate a flight's summary.
/// </summary>
public sealed partial class SessionsViewModel : ObservableObject, IDisposable
{
    private const string SummaryFilter = "Markdown summary (*.md)|*.md|All files (*.*)|*.*";
    private const string TrackFilter = "GPX track (*.gpx)|*.gpx|All files (*.*)|*.*";
    private const string BundleFilter = "ZIP archive (*.zip)|*.zip|All files (*.*)|*.*";

    private readonly GcsAppServices _services;
    private readonly IAppDialogs _dialogs;
    private readonly DispatcherTimer _clock;
    private readonly List<FlightSessionEntry> _allSessions = new();
    private bool _disposed;

    public SessionsViewModel(
        GcsAppServices services,
        IAppDialogs dialogs,
        FlightState state,
        MapViewModel map,
        GraphViewModel graph)
    {
        _services = services;
        _dialogs = dialogs;
        _services.UnitsChanged += OnUnitsChanged;

        Playback = new SessionPlaybackViewModel(services, state, map, graph);
        Review = new SessionReviewViewModel(services);

        Sessions.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasSessions));
            OnPropertyChanged(nameof(SessionsSummary));
        };

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += (_, _) => UpdateActiveStatus();
        _clock.Start();

        RefreshSessions();
    }

    /// <summary>Map playback for the selected session's recorded frames.</summary>
    public SessionPlaybackViewModel Playback { get; }

    /// <summary>Static altitude profile and event markers for the selected session.</summary>
    public SessionReviewViewModel Review { get; }

    public ObservableCollection<FlightSessionEntry> Sessions { get; } = new();

    public string SessionsDirectory => _services.SessionRecorder.DefaultDirectory;

    public bool HasSessions => Sessions.Count > 0;

    public bool HasSelection => SelectedSession is not null;

    /// <summary>Selected session distance in the active display units.</summary>
    public string SelectedDistanceText => SelectedSession is { } session
        ? Units.FormatDistanceWithUnit(session.Manifest.DistanceMeters, _services.UnitSystem)
        : "—";

    /// <summary>Selected session altitude range in the active display units.</summary>
    public string SelectedAltitudeText
    {
        get
        {
            if (SelectedSession is not { } session
                || session.Manifest.MinAltitude is not double min
                || session.Manifest.MaxAltitude is not double max)
            {
                return "—";
            }

            string unit = Units.AltitudeUnit(_services.UnitSystem);
            return $"{Units.FormatAltitude(min, _services.UnitSystem)} – " +
                   $"{Units.FormatAltitude(max, _services.UnitSystem)} {unit}";
        }
    }

    /// <summary>Free-text filter across the logbook metadata.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionsSummary))]
    [NotifyPropertyChangedFor(nameof(EmptySessionsText))]
    private string searchText = string.Empty;

    public string EmptySessionsText => string.IsNullOrWhiteSpace(SearchText)
        ? "No saved sessions yet. Start one above when the live link is up."
        : "No sessions match this search.";

    public string SessionsSummary
    {
        get
        {
            int total = _allSessions.Count;
            if (!string.IsNullOrWhiteSpace(SearchText))
                return $"{Sessions.Count} of {total} sessions";

            return total switch
            {
                0 => "No saved sessions",
                1 => "1 saved session",
                _ => $"{total.ToString(CultureInfo.InvariantCulture)} saved sessions",
            };
        }
    }

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public string SessionActionLabel => IsRecording ? "Stop session" : "Start session";

    /// <summary>"REC" only while frames are being captured; "IDLE" otherwise.</summary>
    public string SessionBadgeText => IsRecording ? "REC" : "IDLE";

    public string SessionActionHint => IsRecording
        ? "Close the session, stamp the summary and add it to the logbook"
        : "Start a new flight session on the live link";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyPropertyChangedFor(nameof(SelectedDistanceText))]
    [NotifyPropertyChangedFor(nameof(SelectedAltitudeText))]
    private FlightSessionEntry? selectedSession;

    partial void OnSelectedSessionChanged(FlightSessionEntry? value)
    {
        SelectedNotes = value?.Manifest.Notes ?? string.Empty;
        Playback.Load(value);
        Review.Load(value);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SessionActionLabel))]
    [NotifyPropertyChangedFor(nameof(SessionActionHint))]
    [NotifyPropertyChangedFor(nameof(SessionBadgeText))]
    private bool isRecording;

    [ObservableProperty]
    private string activeStatus = "No session recording.";

    [ObservableProperty]
    private string? error;

    /// <summary>Notes for the selected saved session; edited and saved after the flight.</summary>
    [ObservableProperty]
    private string selectedNotes = string.Empty;

    [RelayCommand]
    private void ToggleSession()
    {
        if (IsRecording)
            StopSession();
        else
            StartSession();
    }

    /// <summary>Starts a flight session; false with <see cref="Error"/> when it cannot.</summary>
    public bool StartSession()
    {
        if (IsRecording)
            return true;

        if (Playback.IsReviewActive)
        {
            Error = "Stop the session review before starting a live session.";
            return false;
        }

        if (Playback.HasHistoricalState)
            Playback.ClearHistoricalState();

        if (_services.Replay.IsRunning)
        {
            Error = "Stop the CSV replay before starting a live session.";
            return false;
        }

        if (!_services.LinkConnected)
        {
            Error = "Connect the telemetry link before starting a live session.";
            return false;
        }

        var options = new FlightSessionOptions
        {
            Directory = SessionsDirectory,
            TeamId = _services.Settings.TeamId,
            TeamName = _services.Settings.TeamName,
            ProfileName = _services.Profile.Name,
            ProfilePath = _services.Settings.ProfilePath ?? string.Empty,
            AppVersion = typeof(SessionsViewModel).Assembly.GetName().Version?.ToString() ?? string.Empty,
            OperatorName = Environment.UserName,
        };

        if (!_services.SessionRecorder.Start(options))
        {
            Error = _services.SessionRecorder.LastError ?? "Could not start the session.";
            IsRecording = false;
            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Danger,
                "Flight session could not start",
                _services.SessionRecorder.LastError,
                "session");
            return false;
        }

        Error = null;
        IsRecording = true;
        ActiveStatus = "RECORDING · 00:00:00 · waiting for the first frame";

        if (_services.SessionRecorder.CurrentDirectory is string directory)
        {
            _services.SetLogDirectory(Path.Combine(directory, FlightCsvExport.FolderName));
            _services.EventLog.StartSession(directory);
            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Info,
                $"Flight session {_services.SessionRecorder.ActiveManifest?.Id} started",
                $"Profile: {options.ProfileName}",
                "session");
        }

        UpdateActiveStatus();
        return true;
    }

    /// <summary>Closes the active session and returns its final manifest.</summary>
    public FlightSessionManifest? StopSession()
    {
        FlightSessionManifest? manifest = _services.SessionRecorder.Stop();
        _services.SetLogDirectory(null);
        IsRecording = false;

        if (manifest is null)
        {
            Error = _services.SessionRecorder.LastError ?? "No session was recording.";
            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Warning,
                "Flight session stop requested with no active session",
                _services.SessionRecorder.LastError,
                "session");
            _services.EventLog.EndSession();
            UpdateActiveStatus();
            return null;
        }

        _services.EventLog.Write(
            FlightEventKind.Session,
            FlightEventSeverity.Info,
            $"Flight session {manifest.Id} saved",
            $"{manifest.Frames:N0} frames · {manifest.TrackPoints:N0} track points · {Units.FormatDistanceWithUnit(manifest.DistanceMeters, _services.UnitSystem)}",
            "session");
        _services.EventLog.EndSession();

        Error = null;
        RefreshSessions();
        SelectedSession = Sessions.FirstOrDefault(s => s.Id == manifest.Id) ?? SelectedSession;
        ActiveStatus =
            $"Saved {manifest.Id} · {manifest.Frames:N0} frames · {manifest.TrackPoints:N0} track points.";
        ClearSessionAlarms();
        return manifest;
    }

    private void ClearSessionAlarms()
    {
        _services.Alarms.Clear("session.write");
        _services.Alarms.Clear("session.link");
        _services.Alarms.Clear("session.idle");
    }

    [RelayCommand]
    private void RefreshSessions()
    {
        string? selectedId = SelectedSession?.Id;
        string? activeId = _services.SessionRecorder.ActiveManifest?.Id;

        _allSessions.Clear();
        foreach (FlightSessionEntry session in FlightSessionRecorder.LoadSessions(SessionsDirectory))
        {
            if (session.Id != activeId)
                _allSessions.Add(session);
        }

        ApplyFilter(selectedId);
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(SessionsSummary));
    }

    private void ApplyFilter(string? preferredId = null)
    {
        string? selectedId = preferredId ?? SelectedSession?.Id;
        string query = (SearchText ?? string.Empty).Trim();

        Sessions.Clear();
        foreach (FlightSessionEntry session in _allSessions)
        {
            if (Matches(session, query))
                Sessions.Add(session);
        }

        if (selectedId is not null)
            SelectedSession = Sessions.FirstOrDefault(session => session.Id == selectedId);

        SelectedSession ??= Sessions.FirstOrDefault();
        OnPropertyChanged(nameof(HasSessions));
        OnPropertyChanged(nameof(SessionsSummary));
    }

    private static bool Matches(FlightSessionEntry session, string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return true;

        return Contains(session.Id, query)
            || Contains(session.StartedText, query)
            || Contains(session.ProfileText, query)
            || Contains(session.TeamText, query)
            || Contains(session.OperatorText, query)
            || Contains(session.NotesText, query)
            || Contains(session.StatusText, query)
            || Contains(session.LastModeText, query)
            || Contains(session.LastStateText, query);
    }

    private static bool Contains(string value, string query)
        => value.Contains(query, StringComparison.OrdinalIgnoreCase);

    [RelayCommand]
    private void ExportSummary()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before exporting.";
            return;
        }

        string? path = _dialogs.SaveFile(
            "Export session summary",
            SummaryFilter,
            session.Id + ".md");

        if (path is null)
            return;

        Error = FlightSessionRecorder.ExportSummary(session, path, out string? error)
            ? null
            : error ?? "Could not export the summary.";
    }

    [RelayCommand]
    private void ExportTrack()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before exporting a track.";
            return;
        }

        string? path = _dialogs.SaveFile(
            "Export session track",
            TrackFilter,
            session.Id + ".gpx");

        if (path is null)
            return;

        Error = FlightSessionRecorder.ExportTrackGpx(session, path, out string? error)
            ? null
            : error ?? "Could not export the track.";
    }

    [RelayCommand]
    private void ExportBundle()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before exporting a bundle.";
            return;
        }

        string? path = _dialogs.SaveFile(
            "Export session bundle",
            BundleFilter,
            session.Id + ".zip");

        if (path is null)
            return;

        Error = FlightSessionRecorder.ExportBundle(session, path, out string? error)
            ? null
            : error ?? "Could not export the session bundle.";
    }

    /// <summary>Copies this flight's CSV logs, under their own names, to a folder or USB drive.</summary>
    [RelayCommand]
    private void ExportCsv()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before exporting its CSV logs.";
            return;
        }

        if (FlightCsvExport.Files(session.DirectoryPath).Length == 0)
        {
            Error = "This session has no CSV logs. Logs are saved per flight when logging is on.";
            return;
        }

        string? target = _dialogs.PickFolder("Export flight CSV logs to");
        if (target is null)
            return;

        try
        {
            string[] conflicts = FlightCsvExport.Conflicts(session.DirectoryPath, target);
            if (conflicts.Length > 0
                && !_dialogs.Confirm(
                    $"These files already exist in {target}:\n\n{string.Join('\n', conflicts)}\n\nReplace them?",
                    "Replace CSV files"))
            {
                return;
            }

            int copied = FlightCsvExport.Copy(session.DirectoryPath, target, overwrite: conflicts.Length > 0);
            ActiveStatus = $"Exported {copied} CSV file(s) to {target}";
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Error = $"Could not export the CSV logs: {ex.Message}";
        }
    }

    [RelayCommand]
    private void OpenSessionFolder()
    {
        if (SelectedSession is { } session)
            OpenFolder(session.DirectoryPath);
    }

    [RelayCommand]
    private void OpenSessionsFolder() => OpenFolder(SessionsDirectory);

    [RelayCommand]
    private void SaveNotes()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before saving notes.";
            return;
        }

        string notes = (SelectedNotes ?? string.Empty).Trim();
        if (!FlightSessionRecorder.UpdateNotes(session, notes, out string? error))
        {
            Error = error ?? "Could not save the session notes.";
            return;
        }

        var updated = session with
        {
            Manifest = session.Manifest with { Notes = notes },
        };

        int allIndex = _allSessions.FindIndex(entry => entry.Id == session.Id);
        if (allIndex >= 0)
            _allSessions[allIndex] = updated;

        ApplyFilter(updated.Id);
        Error = null;
        _services.EventLog.Write(
            FlightEventKind.Session,
            FlightEventSeverity.Info,
            $"Session notes updated: {session.Id}",
            notes,
            "session");
    }

    [RelayCommand]
    private void DeleteSession()
    {
        if (SelectedSession is not { } session)
        {
            Error = "Select a session before deleting it.";
            return;
        }

        if (!_dialogs.Confirm(
                $"Delete the saved session {session.Id}?\n\n" +
                "The folder, manifest, track, frame log, events and this flight's CSV logs are removed " +
                "permanently. Export the CSV logs first if you still need them.",
                "Delete flight session"))
        {
            return;
        }

        Playback.Load(null);
        Review.Clear();

        if (!FlightSessionRecorder.DeleteSession(session, out string? error))
        {
            Error = error ?? "Could not delete the session.";
            return;
        }

        _services.EventLog.Write(
            FlightEventKind.Session,
            FlightEventSeverity.Warning,
            $"Saved session deleted: {session.Id}",
            session.DirectoryPath,
            "session");

        Error = null;
        SelectedSession = null;
        RefreshSessions();
    }

    private void OpenFolder(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Error = $"Could not open {path}: {ex.Message}";
        }
    }

    private void UpdateActiveStatus()
    {
        FlightSessionManifest? manifest = _services.SessionRecorder.ActiveManifest;
        if (manifest is null)
        {
            IsRecording = false;
            ClearSessionAlarms();
            return;
        }

        TimeSpan duration = DateTimeOffset.UtcNow - manifest.StartedAt;
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;

        IsRecording = true;

        string? writeError = _services.SessionRecorder.LastError;
        if (writeError is not null)
        {
            _services.Alarms.Raise(
                "session.write",
                AlarmSeverity.Danger,
                "SESSION LOG WRITE FAILED",
                writeError);
        }
        else
        {
            _services.Alarms.Clear("session.write");
        }

        if (!_services.LinkConnected)
        {
            _services.Alarms.Raise(
                "session.link",
                AlarmSeverity.Warning,
                "SESSION RECORDING WITHOUT A LINK",
                "The flight session is open but the telemetry link is closed.");
        }
        else
        {
            _services.Alarms.Clear("session.link");
        }

        TimeSpan? age = _services.LastLiveFrameAge;
        if (_services.LinkConnected && age is { } lastFrame && lastFrame > TimeSpan.FromSeconds(10))
        {
            _services.Alarms.Raise(
                "session.idle",
                AlarmSeverity.Warning,
                "SESSION IDLE",
                "No live frame for more than 10 s; the session keeps recording.");
        }
        else
        {
            _services.Alarms.Clear("session.idle");
        }

        string suffix = writeError is not null ? " · WRITE ERROR" : string.Empty;
        ActiveStatus = string.Create(
            CultureInfo.InvariantCulture,
            $"RECORDING · {duration:hh\\:mm\\:ss} · {manifest.Frames:N0} frames · {manifest.TrackPoints:N0} track points{suffix}");
    }

    private void OnUnitsChanged(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(SelectedDistanceText));
        OnPropertyChanged(nameof(SelectedAltitudeText));
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _clock.Stop();
        _services.UnitsChanged -= OnUnitsChanged;

        Playback.Dispose();
        Review.Dispose();

        // The recorder itself is finalized by GcsAppServices.Dispose; stamp the event
        // mirror now so a station exit is explained in the session record.
        if (_services.SessionRecorder.IsRecording)
        {
            _services.EventLog.Write(
                FlightEventKind.Session,
                FlightEventSeverity.Warning,
                "Flight session closed by station exit",
                _services.SessionRecorder.ActiveManifest?.Id,
                "session");
        }

        _services.EventLog.EndSession();
    }
}
