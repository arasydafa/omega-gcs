using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Operate workspace: every live card (voltage, container count, temperature, altitude incl.
/// running maximum, GPS, payload 1/2 blocks) plus the released R/N chips.
///
/// Formatting mirrors legacy ShowTelemetryData (Form1.cs L1402-1489): altitude 000.0,
/// voltage 0.00, temperature 00.0, packet counts 0000, sats 00 - but rendered with the
/// invariant culture (the base GUI corrupted these numbers on comma-decimal locales).
/// </summary>
public sealed partial class FlightDataViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private double _maxAltitude;

    public FlightDataViewModel(GcsAppServices services, FlightState state)
    {
        _services = services;
        State = state;
        _services.FrameAccepted += OnFrameAccepted;
    }

    public FlightState State { get; }

    // ----- container ------------------------------------------------------

    [ObservableProperty]
    private string voltageValue = "0.00";

    [ObservableProperty]
    private string containerPacketCount = "0000";

    [ObservableProperty]
    private string temperatureValue = "00.0";

    [ObservableProperty]
    private string altitudeValue = "000.0";

    [ObservableProperty]
    private string altitudeMaxValue = "000.0";

    // ----- GPS ------------------------------------------------------------

    [ObservableProperty]
    private string gpsLatitude = "0.0000";

    [ObservableProperty]
    private string gpsLongitude = "000.0000";

    [ObservableProperty]
    private string gpsTime = "00:00:00";

    [ObservableProperty]
    private string gpsAltitude = "000.0";

    [ObservableProperty]
    private string gpsSatellites = "00";

    // ----- payload 1 ------------------------------------------------------

    [ObservableProperty]
    private string payload1PacketCount = "0000";

    [ObservableProperty]
    private string payload1Altitude = "000.0";

    [ObservableProperty]
    private string payload1Temperature = "00.0";

    [ObservableProperty]
    private string payload1RotationRate = "0000";

    [ObservableProperty]
    private string payload1Released = "N";

    /// <summary>True → green "R" chip, false → red "N" chip.</summary>
    [ObservableProperty]
    private bool payload1IsReleased;

    // ----- payload 2 ------------------------------------------------------

    [ObservableProperty]
    private string payload2PacketCount = "0000";

    [ObservableProperty]
    private string payload2Altitude = "000.0";

    [ObservableProperty]
    private string payload2Temperature = "00.0";

    [ObservableProperty]
    private string payload2RotationRate = "0000";

    [ObservableProperty]
    private string payload2Released = "N";

    [ObservableProperty]
    private bool payload2IsReleased;

    // ----- updates --------------------------------------------------------

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Serial reader and replay timer raise this on background threads.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));
    }

    private void Apply(TelemetryPacket packet)
    {
        if (packet.Container is { } container)
        {
            VoltageValue = F(container.Voltage, "0.00");
            ContainerPacketCount = F(container.PacketCount, "0000");
            TemperatureValue = F(container.Temperature, "00.0");
            AltitudeValue = F(container.Altitude, "000.0");

            if (container.Altitude > _maxAltitude)
            {
                _maxAltitude = container.Altitude;
                AltitudeMaxValue = F(_maxAltitude, "000.0");
            }

            GpsLatitude = F(container.Latitude, "0.0000");
            GpsLongitude = F(container.Longitude, "000.0000");
            GpsTime = container.GpsTime;
            GpsAltitude = F(container.GpsAltitude, "000.0");
            GpsSatellites = F(container.GpsSatellites, "00");

            Payload1Released = string.IsNullOrEmpty(container.Sp1Released) ? Payload1Released : container.Sp1Released;
            Payload2Released = string.IsNullOrEmpty(container.Sp2Released) ? Payload2Released : container.Sp2Released;
            Payload1IsReleased = Payload1Released == "R";
            Payload2IsReleased = Payload2Released == "R";

            // Shared chips (mission clock, software state, CMD echo, flight/simulation).
            State.ApplyContainer(container);
        }

        if (packet.Sp1 is { } sp1)
        {
            Payload1PacketCount = F(sp1.PacketCount, "0000");
            Payload1Altitude = F(sp1.Altitude, "000.0");
            Payload1Temperature = F(sp1.Temperature, "00.0");
            Payload1RotationRate = F(Math.Abs(sp1.RotationRate), "0000");
        }

        if (packet.Sp2 is { } sp2)
        {
            Payload2PacketCount = F(sp2.PacketCount, "0000");
            Payload2Altitude = F(sp2.Altitude, "000.0");
            Payload2Temperature = F(sp2.Temperature, "00.0");
            Payload2RotationRate = F(Math.Abs(sp2.RotationRate), "0000");
        }
    }

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);
}
