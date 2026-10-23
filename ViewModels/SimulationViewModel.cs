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

    public SimulationViewModel(GcsAppServices services, FlightState state, IAppDialogs dialogs)
    {
        _services = services;
        _state = state;
        _dialogs = dialogs;

        IntervalText = $"{ReplayEngine.DefaultIntervalMilliseconds} ms";
        RowsLoaded = _services.SimulationSource.Rows.Count;
        _wasRunning = _services.Replay.IsRunning;

        _services.ReplayStateChanged += OnReplayStateChanged;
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

    partial void OnCsvPathChanged(string value) => Error = null;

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
        if (_services.StartSimulation())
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
        var rows = _services.Replay.Count;
        var error = _services.SimulationError;

        // An import also raises this event; only a genuine running→stopped transition
        // invalidates the flight readouts. Stop and natural finish both land here.
        bool stopped = _wasRunning && !running;
        _wasRunning = running;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsRunning = running;
            RowsLoaded = rows;
            Error = error;

            // If a new replay started before this callback ran, leave its state alone.
            if (stopped && !_services.Replay.IsRunning)
                _state.ResetToBoot();
        });
    }
}
