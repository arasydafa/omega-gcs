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
/// CSV Payload tab: the rows going into FLIGHT_&lt;team&gt;_SP1.csv, _SP2.csv, ... — one
/// grid per payload block the mission profile declares (0..N).
///
/// Layout choice: separate grids (one per payload stream), because the legacy GUI had
/// independent tabs — "Payload 1 CSV" with dataGridView3 (Form1.Designer.cs L3080-3161)
/// and "Payload 2 CSV" with dataGridView4 (L3163-3246) — each with its own header and its
/// own log gate. Merging them into one grid with a source column would break that parity.
///
/// Parity: rows land only while the matching switch is ON — legacy WriteLogPayload1 gated
/// by <c>payload1LogStart</c> (Form1.cs L1731-1749, switch at L1660-1723) and
/// WriteLogPayload2 by <c>payload2LogStart</c> (L1863-1881, switch at L1792-1855) — and the
/// 7 columns match TelemetryCsvLogger.PayloadHeader (headers at Form1.Designer.cs
/// L3116-3161 / L3199-3241). Cells use the ShowTelemetryData payload formats (Form1.cs
/// L1471-1478) with the invariant culture. Deviations: no serial-port gate around the
/// append (same decision as LogViewModel), and every grid auto-scrolls to its newest row
/// (the legacy scroll lines at L1751 / L1883 were commented out).
/// </summary>
public sealed partial class CsvPayloadViewModel : ObservableObject
{
    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _stateTimer;

    public CsvPayloadViewModel(GcsAppServices services)
    {
        _services = services;

        // One grid per payload block declared by the mission profile (never hard-coded).
        Payloads = new ObservableCollection<PayloadGridViewModel>();

        for (int i = 0; i < services.Profile.Payloads.Count; i++)
        {
            Payloads.Add(new PayloadGridViewModel(
                services, CsvLogKind.Payload(i), services.Profile.Payloads[i].DisplayLabel(i)));
        }

        _services.FrameAccepted += OnFrameAccepted;
        _services.ProfileChanged += OnProfileChanged;

        // There is no logger event to subscribe to, so poll cheaply: the state chips must
        // follow the Operate workspace switches even while the downlink is silent.
        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _stateTimer.Tick += (_, _) =>
        {
            foreach (PayloadGridViewModel grid in Payloads)
                grid.LogOn = _services.CsvLogger.IsEnabled(grid.Kind);
        };
        _stateTimer.Start();
    }

    /// <summary>One grid (rows, counters, gate) per declared payload, in profile order.</summary>
    public ObservableCollection<PayloadGridViewModel> Payloads { get; }

    /// <summary>
    /// The mission profile was swapped live: one grid per new payload block. Rows are
    /// not carried over - they decoded the previous wire format.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        var grids = new List<PayloadGridViewModel>();

        for (int i = 0; i < _services.Profile.Payloads.Count; i++)
        {
            grids.Add(new PayloadGridViewModel(
                _services, CsvLogKind.Payload(i), _services.Profile.Payloads[i].DisplayLabel(i)));
        }

        Payloads.Clear();
        foreach (var grid in grids)
            Payloads.Add(grid);
    }

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Raised on the serial reader / replay timer threads: format off-thread,
        // mutate the collections on the dispatcher.
        var pending = new List<(PayloadGridViewModel Grid, PayloadLogRow Row)>();

        for (int i = 0; i < Payloads.Count && i < packet.Payloads.Count; i++)
        {
            PayloadGridViewModel grid = Payloads[i];

            if (_services.CsvLogger.IsEnabled(grid.Kind))
                pending.Add((grid, PayloadLogRow.From(packet.Payloads[i])));
        }

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            foreach (PayloadGridViewModel grid in Payloads)
                grid.LogOn = _services.CsvLogger.IsEnabled(grid.Kind);

            foreach ((PayloadGridViewModel grid, PayloadLogRow row) in pending)
            {
                grid.Rows.Add(row);
                while (grid.Rows.Count > PayloadGridViewModel.MaxRows)
                    grid.Rows.RemoveAt(0);
                grid.RowCount = grid.Rows.Count;
                grid.Version++; // → exactly one ScrollIntoView per dispatched append
            }
        });
    }
}

/// <summary>
/// One payload grid: its rows, row count, recording state, log-gate mirror and file path.
/// </summary>
public sealed partial class PayloadGridViewModel : ObservableObject
{
    /// <summary>Display cap; the CSV keeps every row, the grid keeps the newest window.</summary>
    public const int MaxRows = 5000;

    private readonly GcsAppServices _services;

    public PayloadGridViewModel(GcsAppServices services, CsvLogKind kind, string label)
    {
        _services = services;
        Kind = kind;
        Label = label;
        LogOn = services.CsvLogger.IsEnabled(kind);

        // This block's own custom-field columns (each payload may declare different ones);
        // 120 matches the legacy payload columns of this grid.
        CustomColumns = CsvColumnSpec.ForCustomFields(
            services.Profile.CustomPayloadFields(kind.PayloadIndex), minWidth: 120);
    }

    /// <summary>CSV stream this grid feeds.</summary>
    public CsvLogKind Kind { get; }

    /// <summary>Display name from the profile ("Payload 1" or a custom label).</summary>
    public string Label { get; }

    /// <summary>Generated columns for this block's custom fields (empty for the legacy wire).</summary>
    public IReadOnlyList<CsvColumnSpec> CustomColumns { get; }

    /// <summary>Path of this payload's CSV (rotates with the team id).</summary>
    public string FilePath => _services.CsvLogger.FilePath(Kind);

    /// <summary>Grid rows — appended only while this payload's log switch is ON.</summary>
    public ObservableCollection<PayloadLogRow> Rows { get; } = new();

    [ObservableProperty]
    private bool logOn;

    [ObservableProperty]
    private int rowCount;

    /// <summary>Bumped once per appended batch; drives this grid's auto-scroll.</summary>
    [ObservableProperty]
    private int version;
}

/// <summary>
/// One payload grid row (shared by every payload stream). Every cell is a pre-formatted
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

    /// <summary>Profile custom-field cells in wire order (generated columns bind these).</summary>
    public IReadOnlyList<string> CustomCells { get; init; } = Array.Empty<string>();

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
        CustomCells = CustomCellText.From(p.CustomFields),
    };

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string F(int value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string T(string? value)
        => string.IsNullOrWhiteSpace(value) ? Placeholder : value;
}
