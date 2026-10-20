using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Geo;
using Gcs.Core.Models;
using Gcs.Core.Profile;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// PAYLOAD TWIN card: one 3D pane per section the mission profile declares - the
/// container first, then one pane per payload block (the same topology as the payload
/// cards). Every pane carries its section's display label, a freshness state driven by
/// the frame clock, the Y/P/R readout its wire reports, and the R/N release flag the
/// container wire carries for the first two payloads. Pure state:
/// Services/PayloadTwinHost renders one pane per viewport.
///
/// Topology stays agnostic: names, count and fields all come from the profile, so a
/// container-only profile shows no card at all and an N-payload profile gets 1+N panes
/// wrapping two per row. The orbit angle is shared (drag any pane, every pane follows,
/// so attitudes compare across sections); each pane keeps its own zoom because the
/// model scales differ.
/// </summary>
public sealed partial class PayloadTwinViewModel : ObservableObject, IDisposable
{
    /// <summary>How long a payload may stay quiet before its module turns stale.</summary>
    private static readonly TimeSpan StaleAfter = TimeSpan.FromSeconds(3);

    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _clock;

    public PayloadTwinViewModel(GcsAppServices services, MapViewModel map)
    {
        _services = services;
        Map = map;
        Modules = BuildModules(services);

        // The container pane survives profile swaps: its label is fixed and its
        // readings come from the container wire, not from a payload slot.
        ContainerPane = new PayloadTwinModuleViewModel("Container", hasReleaseFlag: false)
        {
            IsContainer = true,
        };
        Panes = new ObservableCollection<PayloadTwinModuleViewModel> { ContainerPane };
        foreach (PayloadTwinModuleViewModel module in Modules)
            Panes.Add(module);

        Camera = new TwinCameraState();

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += OnClockTick;
        _clock.Start();

        // Serial reader and replay timer raise this on background threads; Apply hops
        // onto the dispatcher, the same contract the other Operate cards keep.
        _services.FrameAccepted += OnFrameAccepted;
        _services.ProfileChanged += OnProfileChanged;
        Map.ContainerFixChanged += OnContainerFixChanged;
    }

    /// <summary>The trajectory scene's view model - the twin mirrors its live attitude.</summary>
    public MapViewModel Map { get; }

    /// <summary>App services (profile, settings, events) for the 3D host that renders this card.</summary>
    internal GcsAppServices Services => _services;

    /// <summary>One module per payload block, in profile order (wire routing and the clock).</summary>
    public ObservableCollection<PayloadTwinModuleViewModel> Modules { get; }

    /// <summary>The container pane - pane zero of <see cref="Panes"/>.</summary>
    public PayloadTwinModuleViewModel ContainerPane { get; }

    /// <summary>Every pane in display order: container first, then one per payload block.</summary>
    public ObservableCollection<PayloadTwinModuleViewModel> Panes { get; }

    /// <summary>Orbit angle shared by every pane; each pane keeps its own zoom distance.</summary>
    public TwinCameraState Camera { get; }

    /// <summary>Pane highlighted in 3D (0 = container); -1 = none.</summary>
    [ObservableProperty]
    private int _selectedIndex = -1;

    [RelayCommand]
    private void SelectModule(PayloadTwinModuleViewModel? module)
    {
        int index = module is null ? -1 : Panes.IndexOf(module);
        SelectedIndex = index;

        for (int i = 0; i < Panes.Count; i++)
            Panes[i].IsSelected = i == index;
    }

    // ----- frames -----------------------------------------------------------

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Read the profile on the frame thread: a live swap rebuilds both the parser and
        // the pane list, so a frame parsed with the previous schema must not be applied
        // to the new modules by index. One stale frame is dropped, not rerouted.
        MissionProfile profile = _services.Profile;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (ReferenceEquals(profile, _services.Profile))
                Apply(packet);
        });
    }

    private void Apply(TelemetryPacket packet)
    {
        if (packet.Container is { } container)
        {
            // The container pane's freshness rides the same clock as the payloads.
            ContainerPane.MarkFrame();

            // Legacy rule, same as the payload cards: only overwrite on a non-empty
            // flag, so a sparse frame keeps the last known release state.
            ApplyReleased(0, container.Sp1Released);
            ApplyReleased(1, container.Sp2Released);
        }

        for (int i = 0; i < Modules.Count && i < packet.Payloads.Count; i++)
            Modules[i].Apply(packet.Payloads[i]);
    }

    private void ApplyReleased(int index, string flag)
    {
        if (index >= Modules.Count)
            return;

        PayloadTwinModuleViewModel module = Modules[index];
        if (!module.HasReleaseFlag)
            return;

        if (!string.IsNullOrEmpty(flag))
            module.Released = flag;

        module.IsReleased = module.Released == "R";
    }

    private void OnClockTick(object? sender, EventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        foreach (PayloadTwinModuleViewModel pane in Panes)
            pane.RefreshFreshness(now, StaleAfter);
    }

    // ----- topology ---------------------------------------------------------

    /// <summary>
    /// Builds the modules from the profile. The release flag exists only for the
    /// payloads whose R/N bit the container wire actually carries (the canonical
    /// format knows sp1Released / sp2Released for the first two).
    /// </summary>
    private static ObservableCollection<PayloadTwinModuleViewModel> BuildModules(GcsAppServices services)
    {
        var modules = new ObservableCollection<PayloadTwinModuleViewModel>();
        var schema = services.Parser.Schema;

        for (int i = 0; i < services.Profile.Payloads.Count; i++)
        {
            bool hasReleaseFlag = i switch
            {
                0 => schema.HasContainerField("sp1Released"),
                1 => schema.HasContainerField("sp2Released"),
                _ => false,
            };

            modules.Add(new PayloadTwinModuleViewModel(
                services.Profile.Payloads[i].DisplayLabel(i), hasReleaseFlag));
        }

        return modules;
    }

    // ----- live profile swap ------------------------------------------------

    /// <summary>
    /// The mission profile was swapped live: the module list (one per payload block)
    /// is rebuilt, so the pane list is re-assembled behind the persistent container
    /// pane and every payload viewport is torn down and re-created by the view.
    /// Selection resets - the highlighted pane belonged to the previous topology.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        var modules = BuildModules(_services);

        // The container pane object survives the swap, so the state that belonged to the
        // previous topology is cleared explicitly: no stale selection outline, no readout
        // from fields the new profile may not bind.
        SelectedIndex = -1;
        ContainerPane.IsSelected = false;
        ContainerPane.SetAttitude(null, null, null);

        Modules.Clear();
        foreach (var module in modules)
            Modules.Add(module);

        Panes.Clear();
        Panes.Add(ContainerPane);
        foreach (var module in Modules)
            Panes.Add(module);
    }

    /// <summary>
    /// A container frame landed: the pane's attitude readout follows the profile-bound
    /// Yaw / Pitch / Roll fields exactly the way the 3D scene reads them (raised on the
    /// frame thread, so the push hops onto the dispatcher like Apply does).
    /// </summary>
    private void OnContainerFixChanged(object? sender, EventArgs e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
            ContainerPane.SetAttitude(Map.AttitudeYaw, Map.AttitudePitch, Map.AttitudeRoll));

    public void Dispose()
    {
        _clock.Stop();
        _clock.Tick -= OnClockTick;
        _services.FrameAccepted -= OnFrameAccepted;
        _services.ProfileChanged -= OnProfileChanged;
        Map.ContainerFixChanged -= OnContainerFixChanged;
        GC.SuppressFinalize(this);
    }
}

/// <summary>Freshness of one payload module on the twin.</summary>
public enum TwinModuleStatus
{
    /// <summary>No frame from this payload has ever arrived.</summary>
    Silent,

    /// <summary>A frame arrived within <see cref="PayloadTwinViewModel.StaleAfter"/>.</summary>
    Fresh,

    /// <summary>Frames used to arrive but stopped.</summary>
    Stale,
}

/// <summary>
/// One pane on the twin: display label, the Y/P/R readout of the axes its wire reports,
/// the release chip and the freshness state the host colours the model with.
/// The container is pane zero - same shape, no release flag, attitude pushed from the
/// container wire; payload panes fill their readings from their own stream. Raw axis
/// values stay here for the host - a released payload spins its model with the rate
/// the payload reports.
/// </summary>
public sealed partial class PayloadTwinModuleViewModel : ObservableObject
{
    public PayloadTwinModuleViewModel(string label, bool hasReleaseFlag)
    {
        Label = label;
        HasReleaseFlag = hasReleaseFlag;
        Released = hasReleaseFlag ? "N" : string.Empty;
    }

    /// <summary>Display name from the profile ("Payload 1" or a custom label); "Container".</summary>
    public string Label { get; }

    /// <summary>True for the container pane - the host renders the shell and its attitude pipeline.</summary>
    [ObservableProperty]
    private bool _isContainer;

    /// <summary>True when the container wire carries an R/N flag for this payload.</summary>
    public bool HasReleaseFlag { get; }

    /// <summary>Last frame time of this payload, UTC; null while silent.</summary>
    internal DateTime? LastFrame { get; private set; }

    [ObservableProperty]
    private string _packets = "----";

    [ObservableProperty]
    private string _altitude = "----";

    [ObservableProperty]
    private string _temperature = "--.-";

    [ObservableProperty]
    private string _rotationRate = "----";

    /// <summary>Absolute spin the payload reports, deg/s - the twin spins a released pod with it.</summary>
    [ObservableProperty]
    private double _spinDegreesPerSecond;

    /// <summary>Attitude axes this payload's own stream reports (profile-bound Yaw / Pitch /
    /// Roll custom fields); null on an axis the wire does not carry.</summary>
    [ObservableProperty]
    private double? _yaw;

    [ObservableProperty]
    private double? _pitch;

    [ObservableProperty]
    private double? _roll;

    /// <summary>True → the pane renders this section's own attitude; false → level (north).</summary>
    [ObservableProperty]
    private bool _hasAttitude;

    /// <summary>Compact Y / P / R line under the model ("Y 12 · P ·· R -3.4"); "··" on an unbound axis.</summary>
    [ObservableProperty]
    private string _attitudeText = "Y ·· P ·· R ··";

    [ObservableProperty]
    private string _released = "N";

    /// <summary>True → the pod drifts off the shell and spins; false → it seats flush.</summary>
    [ObservableProperty]
    private bool _isReleased;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private TwinModuleStatus _status = TwinModuleStatus.Silent;

    internal void Apply(PayloadTelemetry payload)
    {
        LastFrame = DateTime.UtcNow;
        Packets = F(payload.PacketCount, "0000");
        Altitude = F(payload.Altitude, "000.0");
        Temperature = F(payload.Temperature, "00.0");
        RotationRate = F(Math.Abs(payload.RotationRate), "000");
        SpinDegreesPerSecond = Math.Abs(payload.RotationRate);

        // The pane orients from its OWN stream: the profile-bound Yaw / Pitch / Roll
        // custom fields, the same convention the container attitude reads.
        AttitudeSample attitude = AttitudeSample.FromCustomFields(payload.CustomFields);
        SetAttitude(attitude.Heading, attitude.Pitch, attitude.Roll);

        Status = TwinModuleStatus.Fresh;
    }

    /// <summary>The container wire arrived without payload slots: the pane counts it fresh at once.</summary>
    internal void MarkFrame()
    {
        LastFrame = DateTime.UtcNow;
        Status = TwinModuleStatus.Fresh;
    }

    /// <summary>
    /// Raised once after <see cref="SetAttitude"/> has written all four values, so the
    /// host recomputes the orientation once per frame instead of once per axis.
    /// </summary>
    internal event Action? AttitudeChanged;

    /// <summary>Publishes the axes this section's wire reports and the readout beside it; the
    /// host resolves an unbound axis from the GPS track (container) or the identity (payload).</summary>
    internal void SetAttitude(double? yaw, double? pitch, double? roll)
    {
        Yaw = yaw;
        Pitch = pitch;
        Roll = roll;
        HasAttitude = yaw is not null || pitch is not null || roll is not null;
        AttitudeText = $"Y {Axis(yaw)} P {Axis(pitch)} R {Axis(roll)}";
        AttitudeChanged?.Invoke();
    }

    private static string Axis(double? value)
        => value?.ToString("0.#", CultureInfo.InvariantCulture) ?? "··";

    internal void RefreshFreshness(DateTime now, TimeSpan staleAfter)
    {
        if (LastFrame is null)
            Status = TwinModuleStatus.Silent;
        else if (now - LastFrame.Value > staleAfter)
            Status = TwinModuleStatus.Stale;
        else
            Status = TwinModuleStatus.Fresh;
    }

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}

/// <summary>
/// Orbit angle shared by every pane of the twin card: drag in one viewport and every
/// pane follows at the same yaw / pitch, so the sections' attitudes read side by side.
/// Zoom distance stays per pane - the container shell and the payload models carry
/// different physical scales, and one distance could not frame both.
/// </summary>
public sealed class TwinCameraState
{
    private const double MinPitch = 5.0;
    private const double MaxPitch = 85.0;

    public TwinCameraState()
    {
        // TEMP DIAGNOSTIC: OMEGA_SELFTEST_TWIN_ORBIT=1 parks the shared orbit at a fixed
        // 3/4-from-above angle for the self-test capture; hardening removes this with the
        // rest of the self-test block.
        if (Environment.GetEnvironmentVariable("OMEGA_SELFTEST_TWIN_ORBIT") == "1")
        {
            Yaw = 38.0;
            Pitch = 16.0;
        }
    }

    public double Yaw { get; private set; } = 38.0;

    public double Pitch { get; private set; } = 16.0;

    /// <summary>Raised after every orbit step; each pane host re-applies its camera.</summary>
    public event Action? Changed;

    /// <summary>Drag the shared orbit: yaw follows the horizontal delta, pitch the vertical one.</summary>
    public void Orbit(double dx, double dy)
    {
        Yaw -= dx * 0.4;
        Pitch = Math.Clamp(Pitch + dy * 0.4, MinPitch, MaxPitch);
        Changed?.Invoke();
    }
}
