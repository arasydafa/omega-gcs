using System.Globalization;
using System.IO;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Post-flight map playback for one saved session. It reads <c>frames.jsonl</c> and feeds
/// each raw line through the replay-origin parser path, so the map and readouts move
/// without touching the live link, CSV logs, MQTT or link health.
///
/// Review is deliberately blocked while a live link or a live session is active; mixing
/// historical frames with a live flight would make the readouts lie.
/// </summary>
public sealed partial class SessionPlaybackViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private readonly FlightState _state;
    private readonly MapViewModel _map;
    private readonly GraphViewModel _graph;
    private readonly DispatcherTimer _timer;

    private IReadOnlyList<SessionFrame> _frames = Array.Empty<SessionFrame>();
    private FlightSessionEntry? _session;
    private bool _frameFileExists;
    private int _index;
    private bool _syncingPosition;
    private bool _ownsReplayState;
    private bool _historyOnMap;
    private bool _disposed;

    public SessionPlaybackViewModel(
        GcsAppServices services,
        FlightState state,
        MapViewModel map,
        GraphViewModel graph)
    {
        _services = services;
        _state = state;
        _map = map;
        _graph = graph;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += OnTick;
        _services.LinkStateChanged += OnLinkStateChanged;
    }

    private void OnLinkStateChanged(object? sender, EventArgs e)
    {
        if (_disposed || !_services.LinkConnected)
            return;

        Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            StopForLiveLink();
        else
            dispatcher.BeginInvoke(StopForLiveLink);
    }

    private void StopForLiveLink()
    {
        if (!IsReviewActive && !_historyOnMap)
            return;

        StopPlayback(rewind: false);
        ClearHistoricalState();
        Error = "The live link came up; session review stopped so live data cannot mix with history.";
        Status = "Review stopped: live link connected.";
    }

    /// <summary>
    /// Drops historical map/graph/readout state before live data takes over. A stopped
    /// review keeps its final frame on screen for reading; this is the explicit hand-back.
    /// </summary>
    public void ClearHistoricalState()
    {
        if (!_historyOnMap && !_ownsReplayState)
            return;

        _map.PrepareForReplay();
        _graph.ResetSeries();
        _services.ResetHistory();
        _state.ResetToBoot();
        _historyOnMap = false;
        SetReplayOwnership(false);
    }

    public IReadOnlyList<double> SpeedOptions { get; } = new[] { 1.0, 2.0, 4.0, 8.0 };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    [NotifyPropertyChangedFor(nameof(IsReviewActive))]
    private bool isPlaying;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PlayLabel))]
    private bool isPaused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(MaxPosition))]
    private int position;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    [NotifyPropertyChangedFor(nameof(MaxPosition))]
    [NotifyPropertyChangedFor(nameof(HasFrames))]
    [NotifyPropertyChangedFor(nameof(CanPlay))]
    private int count;

    [ObservableProperty]
    private double speed = 1.0;

    [ObservableProperty]
    private bool loop;

    [ObservableProperty]
    private string status = "Select a session to review.";

    [ObservableProperty]
    private string? error;

    public bool HasFrames => _frameFileExists || Count > 0;

    public bool CanPlay => HasFrames;

    /// <summary>True while a session owns the station, including a scrubbed frame.</summary>
    public bool IsReviewActive => IsPlaying || _ownsReplayState;

    /// <summary>True when the map/graphs still show historical data after playback stopped.</summary>
    public bool HasHistoricalState => _historyOnMap;

    private void SetReplayOwnership(bool owned)
    {
        if (_ownsReplayState == owned)
            return;

        _ownsReplayState = owned;
        OnPropertyChanged(nameof(IsReviewActive));
    }

    public string PlayLabel => IsPlaying && !IsPaused ? "Pause" : IsPaused ? "Resume" : "Play";

    public int MaxPosition => Math.Max(Count - 1, 0);

    public string ProgressText => Count == 0
        ? "—"
        : $"{Math.Min(Position + 1, Count).ToString(CultureInfo.InvariantCulture)} / {Count.ToString(CultureInfo.InvariantCulture)} frames";

    /// <summary>Loads a session's review state; the frame log itself waits for Play.</summary>
    public void Load(FlightSessionEntry? session)
    {
        StopPlayback(rewind: true);
        _session = session;
        _frames = Array.Empty<SessionFrame>();
        _frameFileExists = session is not null && File.Exists(session.FramesPath);
        Count = 0;
        Position = 0;
        OnPropertyChanged(nameof(HasFrames));
        OnPropertyChanged(nameof(CanPlay));

        if (session is null)
        {
            Status = "Select a session to review.";
            Error = null;
            return;
        }

        if (!_frameFileExists)
        {
            Status = "This session has no replayable frame log.";
            Error = "Only sessions recorded after frame capture was added can replay on the map.";
            return;
        }

        Status = "Ready to load the saved frame log.";
        Error = null;
    }

    /// <summary>Reads the frame log on first use; selection alone never pays this cost.</summary>
    private bool EnsureFramesLoaded()
    {
        if (_frames.Count > 0)
            return true;

        if (_session is null || !_frameFileExists)
        {
            Error = "This session has no frame log.";
            return false;
        }

        _frames = FlightSessionRecorder.LoadFrames(_session.FramesPath, out string? error);
        Count = _frames.Count;

        if (error is not null || _frames.Count == 0)
        {
            _frameFileExists = false;
            Error = error ?? "The session frame log is empty.";
            Status = "This session has no replayable frame log.";
            OnPropertyChanged(nameof(HasFrames));
            OnPropertyChanged(nameof(CanPlay));
            return false;
        }

        Error = null;
        Status = $"Loaded {Count.ToString("N0", CultureInfo.InvariantCulture)} frames.";
        return true;
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (IsPlaying && !IsPaused)
        {
            PausePlayback();
            return;
        }

        StartPlayback();
    }

    [RelayCommand]
    private void Stop() => StopPlayback(rewind: true);

    partial void OnSpeedChanged(double value)
    {
        if (value <= 0)
            Speed = 1.0;
    }

    partial void OnPositionChanged(int value)
    {
        if (_syncingPosition || _frames.Count == 0)
            return;

        if (_services.SessionRecorder.IsRecording)
        {
            Error = "Stop the live flight session before reviewing a saved one.";
            return;
        }

        if (_services.LinkConnected)
        {
            Error = "Disconnect the live telemetry link before reviewing a session.";
            return;
        }

        if (_services.Replay.IsRunning)
        {
            Error = "Stop the CSV replay before reviewing a saved session.";
            return;
        }

        _index = Math.Clamp(value, 0, _frames.Count - 1);

        // Scrubbing paints the frame under the slider; playback, when running, continues
        // from the same index on the next tick.
        _historyOnMap = true;
        SetReplayOwnership(true);
        _state.IsReplaying = true;
        _services.ApplyReplayLine(_frames[_index].Line, _session?.Manifest.TeamId);
        OnPropertyChanged(nameof(ProgressText));
    }

    private void StartPlayback()
    {
        if (_services.SessionRecorder.IsRecording)
        {
            Error = "Stop the live flight session before reviewing a saved one.";
            return;
        }

        if (_services.LinkConnected)
        {
            Error = "Disconnect the live telemetry link before reviewing a session.";
            return;
        }

        if (_services.Replay.IsRunning)
        {
            Error = "Stop the CSV replay before reviewing a saved session.";
            return;
        }

        if (!EnsureFramesLoaded())
            return;

        if (IsPaused)
        {
            IsPaused = false;
            IsPlaying = true;
            _timer.Start();
            _state.IsReplaying = true;
            _historyOnMap = true;
            SetReplayOwnership(true);
            Status = $"Playing at {Speed:0.#}×.";
            return;
        }

        if (_index >= _frames.Count)
            _index = 0;

        if (!_ownsReplayState)
        {
            _index = 0;
            _map.PrepareForReplay();
            _graph.ResetSeries();
            _services.ResetHistory();
            _state.ResetToBoot();
        }

        _state.IsReplaying = true;
        _historyOnMap = true;
        SetReplayOwnership(true);
        Error = null;
        IsPlaying = true;
        IsPaused = false;
        _timer.Start();
        Status = $"Playing {_session?.Id} at {Speed:0.#}×.";
        _services.EventLog.Write(
            FlightEventKind.Session,
            FlightEventSeverity.Info,
            $"Session review started: {_session?.Id}",
            source: "session");
    }

    private void PausePlayback()
    {
        if (!IsPlaying)
            return;

        _timer.Stop();
        IsPaused = true;
        Status = "Review paused.";
    }

    private void StopPlayback(bool rewind)
    {
        _timer.Stop();
        IsPlaying = false;
        IsPaused = false;

        if (_ownsReplayState)
        {
            _state.IsReplaying = false;
            SetReplayOwnership(false);
        }

        if (rewind)
        {
            _index = 0;
            _syncingPosition = true;
            Position = 0;
            _syncingPosition = false;
        }

        ClearHistoricalState();

        if (_frames.Count > 0)
            Status = rewind ? "Review stopped." : Status;
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (_disposed || !IsPlaying || IsPaused || _frames.Count == 0)
            return;

        int batch = Math.Max(1, (int)Math.Round(Speed * 2));

        for (int i = 0; i < batch; i++)
        {
            if (_index >= _frames.Count)
            {
                if (Loop)
                {
                    _index = 0;
                }
                else
                {
                    Finish();
                    return;
                }
            }

            _services.ApplyReplayLine(_frames[_index].Line, _session?.Manifest.TeamId);

            _index++;
            _syncingPosition = true;
            Position = _index >= _frames.Count ? _frames.Count - 1 : _index;
            _syncingPosition = false;
        }

        OnPropertyChanged(nameof(ProgressText));
    }

    private void Finish()
    {
        _timer.Stop();
        IsPlaying = false;
        IsPaused = false;

        if (_ownsReplayState)
        {
            _state.IsReplaying = false;
            SetReplayOwnership(false);
        }

        ClearHistoricalState();
        Status = $"Review finished at frame {Count.ToString(CultureInfo.InvariantCulture)}.";
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTick;
        _services.LinkStateChanged -= OnLinkStateChanged;

        if (_ownsReplayState)
        {
            _state.IsReplaying = false;
            SetReplayOwnership(false);
        }
    }
}
