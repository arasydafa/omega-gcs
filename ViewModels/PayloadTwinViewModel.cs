using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Gcs.Core.Geo;
using Gcs.Core.Models;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// PAYLOAD TWIN card: live state for the 3D container twin. One module per payload
/// block the mission profile declares - the same topology as the payload cards - each
/// carrying its raw readings, a freshness state driven by the frame clock and the R/N
/// release flag the container wire carries for the first two payloads. Pure state:
/// Services/PayloadTwinHost turns it into meshes, transforms and materials.
///
/// Topology stays agnostic: names, count and fields all come from the profile, so a
/// container-only profile shows no card at all and an N-payload profile gets N pods.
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

        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _clock.Tick += OnClockTick;
        _clock.Start();

        // Serial reader and replay timer raise this on background threads; Apply hops
        // onto the dispatcher, the same contract the other Operate cards keep.
        _services.FrameAccepted += OnFrameAccepted;
        _services.ProfileChanged += OnProfileChanged;
    }

    /// <summary>The trajectory scene's view model - the twin mirrors its live attitude.</summary>
    public MapViewModel Map { get; }

    /// <summary>App services (profile, settings, events) for the 3D host that renders this card.</summary>
    internal GcsAppServices Services => _services;

    /// <summary>One module per payload block, in profile order.</summary>
    public ObservableCollection<PayloadTwinModuleViewModel> Modules { get; }

    /// <summary>Module highlighted from the legend (and emissive in 3D); -1 = none.</summary>
    [ObservableProperty]
    private int _selectedIndex = -1;

    [RelayCommand]
    private void SelectModule(PayloadTwinModuleViewModel? module)
    {
        int index = module is null ? -1 : Modules.IndexOf(module);
        SelectedIndex = index;

        for (int i = 0; i < Modules.Count; i++)
            Modules[i].IsSelected = i == index;
    }

    // ----- frames -----------------------------------------------------------

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));

    private void Apply(TelemetryPacket packet)
    {
        if (packet.Container is { } container)
        {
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
        foreach (PayloadTwinModuleViewModel module in Modules)
            module.RefreshFreshness(now, StaleAfter);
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
    /// is rebuilt, and the twin card's host rebuilds its pod ring to match. Selection
    /// resets - the highlighted module belonged to the previous topology.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        var modules = BuildModules(_services);

        SelectedIndex = -1;
        Modules.Clear();
        foreach (var module in modules)
            Modules.Add(module);
    }

    public void Dispose()
    {
        _clock.Stop();
        _clock.Tick -= OnClockTick;
        _services.FrameAccepted -= OnFrameAccepted;
        _services.ProfileChanged -= OnProfileChanged;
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
/// One pod on the container twin: display label, live readings (formatted the way the
/// payload cards format them), the release chip and the freshness state the host colours
/// the pod with. Raw values stay here for the host - the spin rate drives the released
/// pod's rotation in the 3D view.
/// </summary>
public sealed partial class PayloadTwinModuleViewModel : ObservableObject
{
    public PayloadTwinModuleViewModel(string label, bool hasReleaseFlag)
    {
        Label = label;
        HasReleaseFlag = hasReleaseFlag;
        Released = hasReleaseFlag ? "N" : string.Empty;
    }

    /// <summary>Display name from the profile ("Payload 1" or a custom label).</summary>
    public string Label { get; }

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

    /// <summary>True → the pod renders at this payload's own attitude; false → flush mount.</summary>
    [ObservableProperty]
    private bool _hasAttitude;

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

        // The pod orients from its OWN stream: the profile-bound Yaw / Pitch / Roll
        // custom fields, the same convention the container attitude reads.
        AttitudeSample attitude = AttitudeSample.FromCustomFields(payload.CustomFields);
        Yaw = attitude.Heading;
        Pitch = attitude.Pitch;
        Roll = attitude.Roll;
        HasAttitude = attitude.Heading is not null || attitude.Pitch is not null || attitude.Roll is not null;

        Status = TwinModuleStatus.Fresh;
    }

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
