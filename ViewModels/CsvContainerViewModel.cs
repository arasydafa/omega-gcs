using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// CSV Container tab: the rows the logger appends to FLIGHT_&lt;team&gt;_C.csv.
///
/// Parity: a row lands only while the container log switch is ON — legacy
/// <c>WriteLogContainer</c> was gated by <c>containerLogStart</c> (Form1.cs L1586-1617,
/// switch toggled at L1513-1578, header written at L1532-1534) — and the 19 columns match
/// <c>TelemetryCsvLogger.ContainerHeader</c> (legacy dataGridView2, Form1.Designer.cs
/// L2920-3078). Cells are pre-formatted with the ShowTelemetryData formats (Form1.cs
/// L1406-1418) but with the invariant culture, so the grid can never throw or show a
/// comma decimal. Deviations: no serial-port gate around the append (same decision as
/// LogViewModel — a desktop replay can log too), and the grid auto-scrolls to the newest
/// row (the legacy scroll lines at L1619 were commented out).
/// </summary>
public sealed partial class CsvContainerViewModel : ObservableObject
{
    /// <summary>Display cap; the CSV keeps every row, the grid keeps the newest window.</summary>
    public const int MaxRows = 5000;

    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _stateTimer;

    public CsvContainerViewModel(GcsAppServices services)
    {
        _services = services;

        // Custom-field columns, appended after the legacy 19 — same order as the file.
        CustomColumns = CsvColumnSpec.ForCustomFields(services.Profile.CustomContainerFields());

        // Seed from the logger's actual state; the switches live in the Operate workspace.
        IsLogging = _services.CsvLogger.IsEnabled(CsvLogKind.Container);
        _services.FrameAccepted += OnFrameAccepted;
        _services.ProfileChanged += OnProfileChanged;

        // There is no logger event to subscribe to, so poll cheaply: the state chip must
        // follow the Flight Data switch even while the downlink is silent.
        _stateTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
        _stateTimer.Tick += (_, _) => IsLogging = _services.CsvLogger.IsEnabled(CsvLogKind.Container);
        _stateTimer.Start();
    }

    /// <summary>Grid rows — appended only while the container log switch is ON.</summary>
    public ObservableCollection<ContainerLogRow> Rows { get; } = new();

    /// <summary>Generated columns for the profile's custom fields (empty for the legacy wire).</summary>
    public IReadOnlyList<CsvColumnSpec> CustomColumns { get; private set; } = [];

    /// <summary>
    /// The mission profile was swapped live: the custom columns follow the new profile
    /// and the grid clears - old rows carried the previous profile's custom cells.
    /// The log file path is re-published too, since the logger was rotated.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        CustomColumns = CsvColumnSpec.ForCustomFields(_services.Profile.CustomContainerFields());
        OnPropertyChanged(nameof(CustomColumns));

        Rows.Clear();
        RowCount = 0;
        RowVersion++;

        OnPropertyChanged(nameof(LogFilePath));
    }

    /// <summary>Live state of the container log switch (CsvLogger.IsEnabled).</summary>
    [ObservableProperty]
    private bool isLogging;

    /// <summary>Rows currently in the grid (shown in the header chip).</summary>
    [ObservableProperty]
    private int rowCount;

    /// <summary>Bumped once per appended batch; drives the auto-scroll attached property.</summary>
    [ObservableProperty]
    private int rowVersion;

    /// <summary>Path of FLIGHT_&lt;team&gt;_C.csv (rotates with the team id, like LogViewModel).</summary>
    public string LogFilePath => _services.CsvLogger.FilePath(CsvLogKind.Container);

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Raised on the serial reader / replay timer threads: format off-thread,
        // mutate the collection on the dispatcher.
        bool enabled = _services.CsvLogger.IsEnabled(CsvLogKind.Container);
        ContainerLogRow? row = enabled && packet.Container is { } container
            ? ContainerLogRow.From(container)
            : null;

        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            IsLogging = enabled;
            if (row is null)
                return;

            Rows.Add(row);
            while (Rows.Count > MaxRows)
                Rows.RemoveAt(0);
            RowCount = Rows.Count;
            RowVersion++; // → exactly one ScrollIntoView per dispatched append
        });
    }
}

/// <summary>
/// One container grid row. Every cell is a pre-formatted invariant-culture string
/// (ShowTelemetryData formats, Form1.cs L1406-1418) with "—" as the never-throw default.
/// </summary>
public sealed class ContainerLogRow
{
    private const string Placeholder = "—";

    public string TeamId { get; init; } = Placeholder;

    public string MissionTime { get; init; } = Placeholder;

    public string PacketCount { get; init; } = Placeholder;

    public string PacketType { get; init; } = Placeholder;

    public string Mode { get; init; } = Placeholder;

    public string Sp1Released { get; init; } = Placeholder;

    public string Sp2Released { get; init; } = Placeholder;

    public string Altitude { get; init; } = Placeholder;

    public string Temperature { get; init; } = Placeholder;

    public string Voltage { get; init; } = Placeholder;

    public string GpsTime { get; init; } = Placeholder;

    public string Latitude { get; init; } = Placeholder;

    public string Longitude { get; init; } = Placeholder;

    public string GpsAltitude { get; init; } = Placeholder;

    public string GpsSatellites { get; init; } = Placeholder;

    public string SoftwareState { get; init; } = Placeholder;

    public string Sp1PacketCount { get; init; } = Placeholder;

    public string Sp2PacketCount { get; init; } = Placeholder;

    public string CmdEcho { get; init; } = Placeholder;

    /// <summary>Profile custom-field cells in wire order (generated columns bind these).</summary>
    public IReadOnlyList<string> CustomCells { get; init; } = Array.Empty<string>();

    public static ContainerLogRow From(ContainerTelemetry c) => new()
    {
        TeamId = F(c.TeamId, "0000"),
        MissionTime = T(c.MissionTime),
        PacketCount = F(c.PacketCount, "0000"),
        PacketType = T(c.PacketType),
        Mode = T(c.Mode),
        Sp1Released = T(c.Sp1Released),
        Sp2Released = T(c.Sp2Released),
        Altitude = F(c.Altitude, "000.0"),
        Temperature = F(c.Temperature, "00.0"),
        Voltage = F(c.Voltage, "0.00"),
        GpsTime = T(c.GpsTime),
        Latitude = F(c.Latitude, "0.0000"),
        Longitude = F(c.Longitude, "000.0000"),
        GpsAltitude = F(c.GpsAltitude, "000.0"),
        GpsSatellites = F(c.GpsSatellites, "00"),
        SoftwareState = T(c.SoftwareState),
        Sp1PacketCount = F(c.Sp1PacketCount, "0000"),
        Sp2PacketCount = F(c.Sp2PacketCount, "0000"),
        CmdEcho = T(c.CmdEcho),
        CustomCells = CustomCellText.From(c.CustomFields),
    };

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string F(int value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    private static string T(string? value)
        => string.IsNullOrWhiteSpace(value) ? Placeholder : value;
}

/// <summary>
/// Auto-scroll helper for the CSV grids: set <see cref="VersionProperty"/> to a value
/// that grew and the grid scrolls to its newest row once, on the dispatcher, after the
/// appended rows have been laid out (loaded priority). Lives in a view model file so the
/// code-behind of every CSV view can stay <c>InitializeComponent()</c> only.
/// </summary>
public static class CsvGridScroll
{
    public static readonly DependencyProperty VersionProperty =
        DependencyProperty.RegisterAttached(
            "Version",
            typeof(int),
            typeof(CsvGridScroll),
            new PropertyMetadata(0, OnVersionChanged));

    public static int GetVersion(DependencyObject d) => (int)d.GetValue(VersionProperty);

    public static void SetVersion(DependencyObject d, int value) => d.SetValue(VersionProperty, value);

    private static void OnVersionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not DataGrid grid)
            return;

        if (e.NewValue is not int next || e.OldValue is not int previous || next <= previous)
            return;

        Application.Current?.Dispatcher.BeginInvoke(
            DispatcherPriority.Loaded,
            new Action(() =>
            {
                int count = grid.Items.Count;
                if (count > 0)
                    grid.ScrollIntoView(grid.Items[count - 1]);
            }));
    }
}
