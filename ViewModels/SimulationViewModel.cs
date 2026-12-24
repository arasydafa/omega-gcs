using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Simulation;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Simulation panel (left rail): import a CSV, start/stop the SIMP replay.
///
/// Parity: Import uses the legacy dialog title/filter and fills the path box
/// (ImportButton_Click L499-512); Send starts the 1000 ms timer that writes
/// #CMD,&lt;team&gt;,SIMP,&lt;type&gt;~ per tick (timerSimulation_Tick L715-730) and flips the
/// chips to Flight OFF / Simulation ACTIVE (button1_Click L703-707). Deviation: stopping
/// actually rewinds the tick counter (the legacy timer kept spinning and throwing).
/// </summary>
public sealed partial class SimulationViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly FlightState _state;
    private readonly IAppDialogs _dialogs;

    /// <summary>Tracks the running→stopped edge so an import does not reset the chips.</summary>
    private bool _wasRunning;

    /// <summary>Suppresses the seek side effect while the engine updates the slider.</summary>
    private bool _syncingPosition;

    public SimulationViewModel(GcsAppServices services, FlightState state, IAppDialogs dialogs)
    {
        _services = services;
        _state = state;
        _dialogs = dialogs;

        IntervalText = $"{ReplayEngine.DefaultIntervalMilliseconds} ms";
        RowsLoaded = _services.SimulationSource.Rows.Count;
        _wasRunning = _services.Replay.IsRunning;
        Count = _services.Replay.Count;
        Position = _services.Replay.CurrentIndex;
        IsPaused = _services.Replay.IsPaused;
        Speed = ReplayEngine.DefaultIntervalMilliseconds / (double)_services.Replay.Interval;
        Loop = _services.Replay.Loop;

        _services.ReplayStateChanged += OnReplayStateChanged;
        _services.SimulationImported += OnSimulationImported;
    }

    /// <summary>The CSV tab loads into the same engine, so this box follows every import.</summary>
    private void OnSimulationImported(object? sender, EventArgs e)
    {
        string path = _services.SimulationPath ?? string.Empty;
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
            CsvPath = path;
        else
            dispatcher.BeginInvoke(() => CsvPath = path);
    }

    /// <summary>Path shown in the import box (legacy csvTextBox).</summary>
    [ObservableProperty]
    private string csvPath = string.Empty;

    [ObservableProperty]
    private bool isRunning;

    [ObservableProperty]
    private int rowsLoaded;

    [ObservableProperty]
    private string? error;

    /// <summary>Legacy timerSimulation.Interval, shown for transparency.</summary>
    [ObservableProperty]
    private string intervalText = string.Empty;

    /// <summary>True while a replay is loaded and active but its timer is suspended.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PauseText))]
    private bool isPaused;

    /// <summary>Play head in rows; the slider writes this to seek.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private int position;

    /// <summary>Number of rows loaded into the engine.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MaxPosition))]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private int count;

    /// <summary>Slider maximum; the last value means \"end of replay\".</summary>
    public int MaxPosition => Math.Max(Count, 1);

    /// <summary>"12 / 100 rows" for the transport bar.</summary>
    public string ProgressText => $"{Math.Min(Position, Count)} / {Count} rows";

    /// <summary>Button label: pause a running replay, resume a paused one.</summary>
    public string PauseText => IsPaused ? "Resume" : "Pause";

    /// <summary>Playback speed multiplier; maps onto the engine tick interval.</summary>
    [ObservableProperty]
    private double speed = 1.0;

    /// <summary>Offered in the transport combo.</summary>
    public IReadOnlyList<double> SpeedOptions { get; } = new[] { 0.5, 1.0, 2.0, 4.0 };

    /// <summary>Wrap at the end instead of stopping the replay.</summary>
    [ObservableProperty]
    private bool loop;

    partial void OnCsvPathChanged(string value) => Error = null;

    partial void OnSpeedChanged(double value)
    {
        if (value > 0)
            _services.SetReplaySpeed(value);
    }

    partial void OnLoopChanged(bool value) => _services.SetReplayLoop(value);

    partial void OnPositionChanged(int value)
    {
        if (!_syncingPosition)
            _services.SeekSimulation(value);
    }

    [RelayCommand]
    private void TogglePause()
    {
        if (_services.Replay.IsPaused)
            _services.ResumeSimulation();
        else
            _services.PauseSimulation();
    }

    [RelayCommand]
    private void Import()
    {
        var path = _dialogs.PickCsvFile();
        if (path is null)
            return;

        if (_services.ImportSimulationCsv(path))
        {
            CsvPath = path;
            Error = null;
        }
        else
        {
            // Keep the previous path: the old file is still the loaded one.
            Error = _services.SimulationError;
        }

        // Replayed rows when they are bound (a rebuilt flight log can have fewer than
        // the file's rows), the file's rows otherwise (header-only / not yet loaded).
        RowsLoaded = _services.Replay.Count > 0
            ? _services.Replay.Count
            : _services.SimulationSource.Rows.Count;
    }

    [RelayCommand]
    private void Start()
    {
        // A session review owns the historical state while it is playing; starting the
        // CSV replay on top would interleave two recordings in the same readouts.
        if (_state.IsReplaying && !_services.Replay.IsRunning)
        {
            Error = "Stop the session review before starting the CSV replay.";
            return;
        }

        if (_services.StartSimulation(message => _dialogs.Confirm(message, "Simulation uplink")))
        {
            _state.SimulationStarted();
            Error = null;
        }
        else
        {
            Error = _services.SimulationError;
        }
    }

    [RelayCommand]
    private void Stop() => _services.StopSimulation();

    private void OnReplayStateChanged(object? sender, EventArgs e)
    {
        var running = _services.Replay.IsRunning;
        var paused = _services.Replay.IsPaused;
        var position = _services.Replay.CurrentIndex;
        var count = _services.Replay.Count;
        var rows = _services.Replay.Count;
        var error = _services.SimulationError;

        // An import also raises this event; only a genuine running→stopped transition
        // invalidates the flight readouts. Stop and natural finish both land here.
        bool stopped = _wasRunning && !running;
        _wasRunning = running;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsRunning = running;
            IsPaused = paused;
            RowsLoaded = rows;
            Count = count;

            _syncingPosition = true;
            Position = position;
            _syncingPosition = false;

            Error = error;

            // If a new replay started before this callback ran, leave its state alone.
            if (stopped && !_services.Replay.IsRunning)
                _state.ResetToBoot();
        });
    }
}
