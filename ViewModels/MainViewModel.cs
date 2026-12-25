using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Omega_Ground_Control_Station.Services;
namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Top-level workspace of the shell: live flight operations, post-flight analysis,
/// station configuration. The switcher in the top bar moves between them.
/// </summary>
public enum GcsWorkspace
{
    Operate,
    Analyze,
    Config,
}

/// <summary>
/// Root view model: composes the shared flight state and every feature view model, and
/// owns the window-level commands (Power, Restart, Settings).
/// The Map / Graph / CSV view models are added by their own views and exposed here too so
/// the shell can bind them once.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    public MainViewModel(GcsAppServices services, IAppDialogs dialogs)
    {
        Services = services;
        Dialogs = dialogs;

        // Seed the chips from the configured station team; 0 = no team configured.
        State = new FlightState(services.Profile) { TeamId = services.Settings.TeamId ?? 0 };

        // A live profile swap re-maps raw software state codes through the new profile.
        services.ProfileChanged += (_, _) => State.UseProfile(services.Profile);
        Telemetry = new TelemetryHealthViewModel(services);
        Alarms = new AlarmCenterViewModel(services);
        Serial = new SerialViewModel(services, dialogs);
        FlightData = new FlightDataViewModel(services, State);
        Cmd = new CmdViewModel(services, State, dialogs);
        Logs = new LogViewModel(services);
        Simulation = new SimulationViewModel(services, State, dialogs);
        Map = new MapViewModel(services);
        Readouts = new ReadoutsViewModel(services);
        PayloadTwin = new PayloadTwinViewModel(services, Map);
        Graph = new GraphViewModel(services);
        Camera = new CameraViewModel(services, dialogs);
        Settings = new SettingsViewModel(services, dialogs);
        ProfileManager = new ProfileManagerViewModel(services, dialogs);
        CsvContainer = new CsvContainerViewModel(services);
        CsvPayload = new CsvPayloadViewModel(services);
        CsvData = new CsvDataViewModel(services);
        Sessions = new SessionsViewModel(services, dialogs, State, Map, Graph);
        Events = new EventsViewModel(services);
        Streams = new StreamsViewModel(services);
        Preflight = new PreflightViewModel(services, Telemetry, Sessions, Logs, dialogs);

        Simulation.PropertyChanged += OnReplayStateChanged;
        Sessions.Playback.PropertyChanged += OnReplayStateChanged;
    }

    public GcsAppServices Services { get; }

    public IAppDialogs Dialogs { get; }

    public FlightState State { get; }

    /// <summary>Shared freshness/reject state behind the top-bar pill and alert banner.</summary>
    public TelemetryHealthViewModel Telemetry { get; }

    /// <summary>Station-wide active alarms, history, acknowledgement and audible cue.</summary>
    public AlarmCenterViewModel Alarms { get; }

    public SerialViewModel Serial { get; }

    public FlightDataViewModel FlightData { get; }

    public CmdViewModel Cmd { get; }

    public LogViewModel Logs { get; }

    public SimulationViewModel Simulation { get; }

    /// <summary>Map tab (container + GCS markers, zoom and Google layers).</summary>
    public MapViewModel Map { get; }

    public ReadoutsViewModel Readouts { get; }

    /// <summary>PAYLOAD TWIN card in the Operate column: the container as a live 3D model.</summary>
    public PayloadTwinViewModel PayloadTwin { get; }

    /// <summary>Graph tab (altitude / temperature / voltage / rotation rate trends).</summary>
    public GraphViewModel Graph { get; }

    /// <summary>Floating MJPEG video panel over the Operate map.</summary>
    public CameraViewModel Camera { get; }

    /// <summary>Config workspace (station identity + broker link).</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>Mission profile picker + editor (Config workspace, left column).</summary>
    public ProfileManagerViewModel ProfileManager { get; }

    /// <summary>CSV Container tab (rows written by the container log switch).</summary>
    public CsvContainerViewModel CsvContainer { get; }

    /// <summary>CSV Payload tab (one grid per payload log the mission profile declares).</summary>
    public CsvPayloadViewModel CsvPayload { get; }

    /// <summary>CSV Data tab (the imported CSV, legacy BindData).</summary>
    public CsvDataViewModel CsvData { get; }

    /// <summary>Flight logbook tab (sessions, summaries and GPX exports).</summary>
    public SessionsViewModel Sessions { get; }

    /// <summary>Station event timeline tab (the durable audit record).</summary>
    public EventsViewModel Events { get; }

    public StreamsViewModel Streams { get; }

    /// <summary>Operate readiness strip and the one-action flight lifecycle.</summary>
    public PreflightViewModel Preflight { get; }

    /// <summary>True while any historical data (CSV or session) owns the station.</summary>
    public bool IsHistoricalReplay => Simulation.IsRunning || Sessions.Playback.IsReviewActive;

    private void OnReplayStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SimulationViewModel.IsRunning) or nameof(SessionPlaybackViewModel.IsPlaying) or nameof(SessionPlaybackViewModel.IsReviewActive))
            OnPropertyChanged(nameof(IsHistoricalReplay));
    }

    /// <summary>Window title shown in the caption bar.</summary>
    public string Title => "Omega Ground Control Station";

    /// <summary>Left station rail visible; toggled from the top bar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RailToggleHint))]
    [NotifyPropertyChangedFor(nameof(ShowSetup))]
    [NotifyPropertyChangedFor(nameof(ShowTelemetry))]
    private bool _isRailVisible;

    /// <summary>Right telemetry column visible; collapsed automatically on narrow windows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TelemetryToggleHint))]
    [NotifyPropertyChangedFor(nameof(ShowTelemetry))]
    private bool _isTelemetryVisible = true;


    [ObservableProperty]
    private bool _isCompact;

    private bool _telemetryPinned;

    public string RailToggleHint => IsRailVisible ? "Hide station setup" : "Show station setup";

    public string TelemetryToggleHint => IsTelemetryVisible
        ? "Hide the telemetry column"
        : "Show the telemetry column";

    /// <summary>
    /// Applies the responsive breakpoints once the shell knows its viewport: the
    /// telemetry column goes on narrow windows (the health pill stays everywhere). A
    /// manual toggle pins the choice so a resize does not undo it.
    /// </summary>
    public void SetViewport(double width, double height = double.PositiveInfinity)
    {
        IsCompact = width < 1500;
        IsShort = height < 850;
        _viewportWidth = width;
        OnPropertyChanged(nameof(ShowTelemetry));
        OnPropertyChanged(nameof(IsTitleHidden));
        // On a low window the transcripts would take the map's height; command status stays.
        if (!_logPinned)
            ShowLog = height >= 850;
        if (!_telemetryPinned)
            IsTelemetryVisible = width >= 1200;
    }

    /// <summary>The setup drawer belongs to Operate and starts closed.</summary>
    public bool ShowSetup => IsRailVisible && Workspace == GcsWorkspace.Operate;

    private double _viewportWidth = double.PositiveInfinity;

    /// <summary>A laptop-height window: the map gets the room, extras fold away.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaletteCollapsed))]
    private bool _isShort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaletteCollapsed))]
    [NotifyPropertyChangedFor(nameof(PaletteToggleText))]
    private bool _showAllCommands;

    public bool IsPaletteCollapsed => IsShort && !ShowAllCommands;

    public string PaletteToggleText => ShowAllCommands ? "Fewer" : "More";

    [RelayCommand]
    private void ToggleCommands() => ShowAllCommands = !ShowAllCommands;

    public bool IsTitleHidden => _viewportWidth < 1200;

    /// <summary>On a narrow window the open drawer borrows the telemetry column's width.</summary>
    public bool ShowTelemetry => IsTelemetryVisible && !(ShowSetup && _viewportWidth < 1700);

    /// <summary>Command transcript and link console under the map.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogToggleText))]
    private bool _showLog = true;

    private bool _logPinned;

    public string LogToggleText => ShowLog ? "Hide log" : "Show log";

    [RelayCommand]
    private void ToggleLog()
    {
        _logPinned = true;
        ShowLog = !ShowLog;
    }

    [RelayCommand]
    private void ToggleRail()
    {
        IsRailVisible = !IsRailVisible;
    }

    [RelayCommand]
    private void ToggleTelemetry()
    {
        _telemetryPinned = true;
        IsTelemetryVisible = !IsTelemetryVisible;
    }

    /// <summary>Active workspace; the shell swaps the content view to match.</summary>
    [ObservableProperty]
    private GcsWorkspace _workspace = GcsWorkspace.Operate;


    partial void OnWorkspaceChanged(GcsWorkspace value) => OnPropertyChanged(nameof(ShowSetup));

    [RelayCommand]
    private void ShowOperate() => Workspace = GcsWorkspace.Operate;

    [RelayCommand]
    private void ShowAnalyze() => Workspace = GcsWorkspace.Analyze;

    [RelayCommand]
    private void ShowConfig() => Workspace = GcsWorkspace.Config;

    [RelayCommand]
    private void Restart()
    {
        if (!Dialogs.Confirm($"{RecordingWarning}Do you want to restart the application?", "Restart Application"))
            return;

        _exitApproved = true;

        // WPF has no Application.Restart(): relaunch the same executable, then close this one.
        var exe = Environment.ProcessPath;
        if (exe is not null)
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe)
            {
                UseShellExecute = true,
                Arguments = "--restart",
            });
        }

        System.Windows.Application.Current?.Shutdown();
    }

    [RelayCommand]
    private void Power()
    {
        if (!Dialogs.Confirm($"{RecordingWarning}Do you want to exit the application?", "Exit Application"))
            return;

        _exitApproved = true;
        System.Windows.Application.Current?.Shutdown();
    }

    private bool _exitApproved;

    private string RecordingWarning
        => Preflight.IsFlightActive ? "A flight is being recorded and will stop.\n\n" : string.Empty;

    /// <summary>
    /// Asked by the window close button and the tray menu: silent when nothing is being
    /// recorded, otherwise the operator has to approve ending the recording.
    /// </summary>
    public bool ConfirmExit()
    {
        if (_exitApproved || !Preflight.IsFlightActive)
            return true;

        _exitApproved = Dialogs.Confirm($"{RecordingWarning}Exit anyway?", "Exit Application");
        return _exitApproved;
    }

    /// <summary>
    /// Unsubscribes the view models that hold service events. Runs before
    /// <see cref="GcsAppServices.Dispose"/> so no handler fires into a dead view model.
    /// </summary>
    public void Dispose()
    {
        Simulation.PropertyChanged -= OnReplayStateChanged;
        Sessions.Playback.PropertyChanged -= OnReplayStateChanged;

        Telemetry.Dispose();
        Alarms.Dispose();
        Cmd.Dispose();
        Map.Dispose();
        Readouts.Dispose();
        PayloadTwin.Dispose();
        Graph.Dispose();
        Camera.Dispose();
        Sessions.Dispose();
        Events.Dispose();
        Streams.Dispose();
        Preflight.Dispose();
        GC.SuppressFinalize(this);
    }
}
