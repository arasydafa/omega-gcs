using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Core.Profile;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Flight / simulation state that several views share: the left rail shows it, the CMD
/// console mutates it (SIM,ENABLE / SIM,ACTIVATE / SIM,DISABLE) and telemetry keeps it
/// fresh from the container's CMD echo. Keeping it in one object avoids a view model
/// reaching into another one.
///
/// The software state is resolved against the mission profile's state catalog: the rail
/// shows the operator label plus a severity token (info/success/warn/danger). Severity
/// tokens are colourless here — the views map them onto theme brushes with DataTriggers
/// so the Omega theme stays the single source of colour.
/// </summary>
public sealed partial class FlightState : ObservableObject
{
    private MissionProfile _profile;

    public FlightState(MissionProfile profile)
    {
        _profile = profile;
        ApplySoftwareState("BOOT");
    }

    /// <summary>Swaps the profile that maps raw software state codes to labels.</summary>
    public void UseProfile(MissionProfile profile) => _profile = profile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TeamIdText))]
    private int teamId = 2722;

    /// <summary>Four-digit team, or "NO TEAM" for a mission-agnostic station.</summary>
    public string TeamIdText => TeamId > 0
        ? TeamId.ToString("0000", System.Globalization.CultureInfo.InvariantCulture)
        : "NO TEAM";

    /// <summary>Mission clock from the container frame, e.g. "15:00:10".</summary>
    [ObservableProperty]
    private string missionTime = "—";

    /// <summary>False until the first container frame: the flight/simulation chips are unknown.</summary>
    [ObservableProperty]
    private bool hasTelemetry;

    /// <summary>
    /// True while a local replay owns the readouts. Recorded mode is still shown for the
    /// mission clock/software state, but it cannot repaint the station's flight/simulation
    /// chips as if a live link had reported them.
    /// </summary>
    [ObservableProperty]
    private bool isReplaying;

    /// <summary>Raw state token exactly as it arrived on the wire (or the boot default).</summary>
    [ObservableProperty]
    private string softwareState = "BOOT";

    /// <summary>Profile label for <see cref="SoftwareState"/>; falls back to the raw token.</summary>
    [ObservableProperty]
    private string softwareStateLabel = "BOOT";

    /// <summary>info / success / warn / danger — drives the state chip colour.</summary>
    [ObservableProperty]
    private string softwareStateSeverity = StateDefinition.AlertSeverity;

    /// <summary>Downlink command echo ("CMD Echo" until the first frame arrives).</summary>
    [ObservableProperty]
    private string cmdEcho = "CMD Echo";

    [ObservableProperty]
    private string flightText = "—";

    /// <summary>True → green chip (Flight ON), false → red chip (Flight OFF).</summary>
    [ObservableProperty]
    private bool flightIsOn;

    [ObservableProperty]
    private string simulationText = "—";

    /// <summary>True → green chip (ENABLE / ACTIVE), false → red chip (DISABLE).</summary>
    [ObservableProperty]
    private bool simulationIsActive;

    /// <summary>
    /// Applies one container frame: mission clock, software state, CMD echo, and the
    /// flight/simulation chips the echo implies (parity with ShowTelemetryData L1446-1469,
    /// with the legacy SIMDISABLE bug — "OFF" on a green chip — deliberately fixed).
    /// </summary>
    public void ApplyContainer(ContainerTelemetry container, bool fromReplay = false)
    {
        MissionTime = container.MissionTime;
        ApplySoftwareState(container.SoftwareState);
        CmdEcho = container.CmdEcho;
        // 0 means the frame carries no team id.
        if (container.TeamId != 0)
            TeamId = container.TeamId;
        HasTelemetry = true;

        // A replay can show historical flight data, but its recorded mode must not make
        // the station look like it has a live flight/simulation transition.
        if (IsReplaying || fromReplay)
            return;

        // The container's mode is the authority for the two chips; the CMD echo below
        // only refines the simulation transition. This prevents a plain flight frame
        // from leaving the chips at their pre-telemetry "—" value.
        if (container.Mode == "F")
        {
            FlightText = "ON";
            FlightIsOn = true;
            SimulationText = "DISABLE";
            SimulationIsActive = false;
        }
        else if (container.Mode == "S")
        {
            FlightText = "OFF";
            FlightIsOn = false;
            SimulationText = "ACTIVE";
            SimulationIsActive = true;
        }

        switch (container.CmdEcho)
        {
            case "SIMENABLE" when container.Mode == "F":
                FlightText = "OFF";
                FlightIsOn = false;
                SimulationText = "ENABLE";
                SimulationIsActive = true;
                break;

            case "SIMACTIVATE" when container.Mode == "S":
                FlightText = "OFF";
                FlightIsOn = false;
                SimulationText = "ACTIVE";
                SimulationIsActive = true;
                break;

            case "SIMDISABLE" when container.Mode == "F":
                FlightText = "ON";
                FlightIsOn = true;
                SimulationText = "DISABLE";
                SimulationIsActive = false;
                break;
        }
    }

    /// <summary>
    /// Chip state after typing a SIM command in the CMD console (Form1.cs L2092-2157).
    /// Keys are team-independent, so the chips update for any configured team.
    /// </summary>
    public void ApplyCommand(string commandKey)
    {
        switch (commandKey)
        {
            case "SIM,ENABLE":
                FlightText = "OFF";
                FlightIsOn = false;
                SimulationText = "ENABLE";
                SimulationIsActive = true;
                break;

            case "SIM,ACTIVATE":
                FlightText = "OFF";
                FlightIsOn = false;
                SimulationText = "ACTIVE";
                SimulationIsActive = true;
                break;

            case "SIM,DISABLE":
                FlightText = "ON";
                FlightIsOn = true;
                SimulationText = "DISABLE";
                SimulationIsActive = false;
                break;
        }
    }

    /// <summary>Chips when a replay starts (Form1.cs button1_Click L703-707).</summary>
    public void SimulationStarted()
    {
        IsReplaying = true;
        FlightText = "OFF";
        FlightIsOn = false;
        SimulationText = "ACTIVE";
        SimulationIsActive = true;
    }

    /// <summary>Reset to the power-on chips (Form_Load L286-289).</summary>
    public void ResetToBoot()
    {
        IsReplaying = false;
        ApplySoftwareState("BOOT");
        HasTelemetry = false;
        MissionTime = "—";
        FlightText = "—";
        FlightIsOn = false;
        SimulationText = "—";
        SimulationIsActive = false;
        CmdEcho = "CMD Echo";
    }

    /// <summary>
    /// Applies one raw state token: keeps the previous value on an empty frame (the
    /// legacy rule) and resolves label + severity through the mission profile catalog.
    /// </summary>
    private void ApplySoftwareState(string? rawValue)
    {
        string raw = string.IsNullOrWhiteSpace(rawValue) ? SoftwareState : rawValue.Trim();
        (string label, string severity) = _profile.ResolveState(raw);

        SoftwareState = raw;
        SoftwareStateLabel = label;
        SoftwareStateSeverity = severity;
    }
}
