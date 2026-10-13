using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// CSV Payload tab: the rows going into FLIGHT_&lt;team&gt;_SP1.csv and _SP2.csv.
///
/// Layout choice: two separate grids (one per payload stream), because the legacy GUI had
/// two independent tabs — "Payload 1 CSV" with dataGridView3 (Form1.Designer.cs L3080-3161)
/// and "Payload 2 CSV" with dataGridView4 (L3163-3246) — each with its own header and its
/// own log gate. Merging them into one grid with a source column would break that parity.
///
/// Parity: rows land only while the matching switch is ON — legacy WriteLogPayload1 gated
/// by <c>payload1LogStart</c> (Form1.cs L1731-1749, switch at L1660-1723) and
/// WriteLogPayload2 by <c>payload2LogStart</c> (L1863-1881, switch at L1792-1855) — and the
/// 7 columns match TelemetryCsvLogger.PayloadHeader (headers at Form1.Designer.cs
/// L3116-3161 / L3199-3241). Cells use the ShowTelemetryData payload formats (Form1.cs
/// L1471-1478) with the invariant culture. Deviations: no serial-port gate around the
/// append (same decision as LogViewModel), and both grids auto-scroll to their newest row
/// (the legacy scroll lines at L1751 / L1883 were commented out).
/// </summary>
public sealed partial class CsvPayloadViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _stateTimer;

    public CsvPayloadViewModel(GcsAppServices services)
    {
        _services = services;

        // Seed from the logger's actual state; the switches live in the Operate workspace.
        Payload1LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload1);
        Payload2LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload2);
        _services.FrameAccepted += OnFrameAccepted;

        // There is no logger event to subscribe to, so poll cheaply: both state chips must
        // follow the Flight Data switches even while the downlink is silent.
        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _stateTimer.Tick += (_, _) =>
        {
            Payload1LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload1);
            Payload2LogOn = _services.CsvLogger.IsEnabled(CsvLogKind.Payload2);
        };
        _stateTimer.Start();
    }

    /// <summary>Payload 1 grid rows — appended only while the SP1 log switch is ON.</summary>
    public ObservableCollection<PayloadLogRow> Payload1Rows { get; } = new();

    /// <summary>Payload 2 grid rows — appended only while the SP2 log switch is ON.</summary>
    public ObservableCollection<PayloadLogRow> Payload2Rows { get; } = new();

    [ObservableProperty]
    private bool payload1LogOn;

    [ObservableProperty]
    private bool payload2LogOn;

    [ObservableProperty]
    private int payload1RowCount;

    [ObservableProperty]
    private int payload2RowCount;

    /// <summary>Bumped once per appended batch; drives the payload 1 auto-scroll.</summary>
    [ObservableProperty]
    private int payload1Version;

    /// <summary>Bumped once per appended batch; drives the payload 2 auto-scroll.</summary>
    [ObservableProperty]
    private int payload2Version;

    /// <summary>Path of FLIGHT_&lt;team&gt;_SP1.csv (rotates with the team id).</summary>
    public string Payload1FilePath => _services.CsvLogger.FilePath(CsvLogKind.Payload1);

    /// <summary>Path of FLIGHT_&lt;team&gt;_SP2.csv (rotates with the team id).</summary>
    public string Payload2FilePath => _services.CsvLogger.FilePath(CsvLogKind.Payload2);

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Raised on the serial reader / replay timer threads: format off-thread,
        // mutate the collections on the dispatcher.
        bool sp1On = _services.CsvLogger.IsEnabled(CsvLogKind.Payload1);
        bool sp2On = _services.CsvLogger.IsEnabled(CsvLogKind.Payload2);

        PayloadLogRow? row1 = sp1On && packet.Sp1 is { } sp1 ? PayloadLogRow.From(sp1) : null;
        PayloadLogRow? row2 = sp2On && packet.Sp2 is { } sp2 ? PayloadLogRow.From(sp2) : null;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Payload1LogOn = sp1On;
            Payload2LogOn = sp2On;

            if (row1 is not null)
            {
                Payload1Rows.Add(row1);
                Payload1RowCount = Payload1Rows.Count;
                Payload1Version++; // → exactly one ScrollIntoView per dispatched append
            }

            if (row2 is not null)
            {
                Payload2Rows.Add(row2);
                Payload2RowCount = Payload2Rows.Count;
                Payload2Version++;
            }
        });
    }
}

/// <summary>
/// One payload grid row (shared by SP1 and SP2). Every cell is a pre-formatted
/// invariant-culture string (ShowTelemetryData formats, Form1.cs L1471-1478) with "—" as
/// the never-throw default.
/// </summary>
public sealed class PayloadLogRow
{
    private const string Placeholder = "—";

    public string TeamId { get; init; } = Placeholder;

    public string MissionTime { get; init; } = Placeholder;

    public string PacketCount { get; init; } = Placeholder;

    public string PacketType { get; init; } = Placeholder;

    public string Altitude { get; init; } = Placeholder;

    public string Temperature { get; init; } = Placeholder;

    public string RotationRate { get; init; } = Placeholder;

    public static PayloadLogRow From(PayloadTelemetry p) => new()
    {
        TeamId = F(p.TeamId, "0000"),
        MissionTime = T(p.MissionTime),
        PacketCount = F(p.PacketCount, "0000"),
        PacketType = T(p.PacketType),
        Altitude = F(p.Altitude, "000.0"),
        Temperature = F(p.Temperature, "00.0"),
        // Same display rule as FlightDataViewModel (legacy stored it as an absolute value).
        RotationRate = F(Math.Abs(p.RotationRate), "0000"),
    };

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string F(int value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string T(string? value)
        => string.IsNullOrWhiteSpace(value) ? Placeholder : value;
}
