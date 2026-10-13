using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Flight / simulation state that several views share: the left rail shows it, the CMD
/// console mutates it (SIM,ENABLE / SIM,ACTIVATE / SIM,DISABLE) and telemetry keeps it
/// fresh from the container's CMD echo. Keeping it in one object avoids a view model
/// reaching into another one.
///
/// Colours are not stored here — the views bind the booleans through DataTriggers so the
/// Omega theme stays the single source of colour.
/// </summary>
public sealed partial class FlightState : ObservableObject
{
    [ObservableProperty]
    private int teamId = 2722;

    /// <summary>Mission clock from the container frame, e.g. "15:00:10".</summary>
    [ObservableProperty]
    private string missionTime = "00:00:00";

    [ObservableProperty]
    private string softwareState = "BOOT";

    /// <summary>Downlink command echo ("CMD Echo" until the first frame arrives).</summary>
    [ObservableProperty]
    private string cmdEcho = "CMD Echo";

    [ObservableProperty]
    private string flightText = "ON";

    /// <summary>True → green chip (Flight ON), false → red chip (Flight OFF).</summary>
    [ObservableProperty]
    private bool flightIsOn = true;

    [ObservableProperty]
    private string simulationText = "DISABLE";

    /// <summary>True → green chip (ENABLE / ACTIVE), false → red chip (DISABLE).</summary>
    [ObservableProperty]
    private bool simulationIsActive;

    /// <summary>
    /// Applies one container frame: mission clock, software state, CMD echo, and the
    /// flight/simulation chips the echo implies (parity with ShowTelemetryData L1446-1469,
    /// with the legacy SIMDISABLE bug — "OFF" on a green chip — deliberately fixed).
    /// </summary>
    public void ApplyContainer(ContainerTelemetry container)
    {
        MissionTime = container.MissionTime;
        SoftwareState = string.IsNullOrWhiteSpace(container.SoftwareState) ? SoftwareState : container.SoftwareState;
        CmdEcho = container.CmdEcho;
        TeamId = container.TeamId;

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
        FlightText = "OFF";
        FlightIsOn = false;
        SimulationText = "ACTIVE";
        SimulationIsActive = true;
    }

    /// <summary>Reset to the power-on chips (Form_Load L286-289).</summary>
    public void ResetToBoot()
    {
        SoftwareState = "BOOT";
        FlightText = "ON";
        FlightIsOn = true;
        SimulationText = "DISABLE";
        SimulationIsActive = false;
        CmdEcho = "CMD Echo";
    }
}
