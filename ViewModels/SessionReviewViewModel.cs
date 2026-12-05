using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Units;
using Gcs.Logging;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Static post-flight review of one session: the selected telemetry profile from
/// track.csv and the event markers from the mirrored events.jsonl. Playback is separate
/// so the operator can read the whole flight even when the map is paused.
/// </summary>
public sealed partial class SessionReviewViewModel : ObservableObject, IDisposable
{
    private const double ChartWidth = 600;
    private const double ChartHeight = 140;
    private const double ChartPadding = 6;

    private readonly GcsAppServices _services;
    private IReadOnlyList<SessionTrackPoint> _points = Array.Empty<SessionTrackPoint>();

    public SessionReviewViewModel(GcsAppServices services)
    {
        _services = services;
        _services.UnitsChanged += OnUnitsChanged;
        Clear();
    }

    private void OnUnitsChanged(object? sender, EventArgs e)
    {
        if (_points.Count >= 2)
            BuildChart(_points);
    }

    public void Dispose()
    {
        _services.UnitsChanged -= OnUnitsChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>Altitude, temperature or voltage points for the selected metric.</summary>
    public PointCollection ProfilePoints { get; } = new();

    public ObservableCollection<string> MetricOptions { get; } = new();

    public ObservableCollection<SessionMarker> Markers { get; } = new();

    public ObservableCollection<FlightEventRow> Events { get; } = new();

    [ObservableProperty]
    private string selectedMetric = "Altitude";

    [ObservableProperty]
    private bool hasChart;

    [ObservableProperty]
    private string chartSummary = "No track points";

    [ObservableProperty]
    private string minValueText = "—";

    [ObservableProperty]
    private string maxValueText = "—";

    [ObservableProperty]
    private string eventsSummary = "No session events";

    public bool HasEvents => Events.Count > 0;

    partial void OnSelectedMetricChanged(string value)
    {
        if (_points.Count >= 2)
            BuildChart(_points);
    }

    public void Load(FlightSessionEntry? session)
    {
        Clear();
        if (session is null)
            return;

        _points = FlightSessionRecorder.ReadTrack(session.TrackPath);
        PopulateMetrics();

        if (_points.Count >= 2)
            BuildChart(_points);

        LoadEvents(session, _points);
        OnPropertyChanged(nameof(HasEvents));
    }

    public void Clear()
    {
        _points = Array.Empty<SessionTrackPoint>();
        ProfilePoints.Clear();
        Markers.Clear();
        Events.Clear();
        MetricOptions.Clear();
        MetricOptions.Add("Altitude");
        SelectedMetric = "Altitude";

        HasChart = false;
        ChartSummary = "No track points";
        MinValueText = "—";
        MaxValueText = "—";
        EventsSummary = "No session events";
        OnPropertyChanged(nameof(HasEvents));
    }

    private void PopulateMetrics()
    {
        MetricOptions.Clear();
        MetricOptions.Add("Altitude");

        if (_points.Any(point => point.Temperature != 0))
            MetricOptions.Add("Temperature");

        if (_points.Any(point => point.Voltage != 0))
            MetricOptions.Add("Voltage");

        if (!MetricOptions.Contains(SelectedMetric))
            SelectedMetric = "Altitude";
    }

    private void BuildChart(IReadOnlyList<SessionTrackPoint> points)
    {
        UnitSystem units = _services.UnitSystem;

        double Value(SessionTrackPoint point) => SelectedMetric switch
        {
            "Temperature" => Units.Temperature(point.Temperature, units),
            "Voltage" => point.Voltage,
            _ => Units.Altitude(point.Altitude, units),
        };

        string unit = SelectedMetric switch
        {
            "Temperature" => Units.TemperatureUnit(units),
            "Voltage" => "V",
            _ => Units.AltitudeUnit(units),
        };

        double min = points.Min(Value);
        double max = points.Max(Value);
        if (Math.Abs(max - min) < 1.0)
        {
            min -= 1;
            max += 1;
        }

        DateTimeOffset start = points[0].At;
        DateTimeOffset end = points[^1].At;
        double seconds = Math.Max(1, (end - start).TotalSeconds);

        ProfilePoints.Clear();

        foreach (SessionTrackPoint point in points)
        {
            double x = Math.Clamp((point.At - start).TotalSeconds / seconds, 0, 1) * ChartWidth;
            double normalized = (Value(point) - min) / (max - min);
            double y = ChartHeight - ChartPadding - normalized * (ChartHeight - 2 * ChartPadding);
            ProfilePoints.Add(new Point(x, y));
        }

        HasChart = true;
        ChartSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"{points.Count:N0} fixes · {FormatDuration(end - start)}");
        MinValueText = $"{min:0.##} {unit}";
        MaxValueText = $"{max:0.##} {unit}";
    }

    private void LoadEvents(FlightSessionEntry session, IReadOnlyList<SessionTrackPoint> points)
    {
        IReadOnlyList<FlightEvent> entries = FlightEventRecorder.Read(session.EventsPath, max: 500);
        if (entries.Count == 0)
            return;

        DateTimeOffset start = points.Count > 0 ? points[0].At : session.Manifest.StartedAt;
        DateTimeOffset end = points.Count > 0 ? points[^1].At : session.Manifest.EndedAt ?? start;
        double seconds = Math.Max(1, (end - start).TotalSeconds);

        // Markers are sampled when the session produced many events; the list below keeps
        // every entry, but the chart must stay readable.
        int stride = Math.Max(1, (int)Math.Ceiling(entries.Count / 80.0));

        for (int i = 0; i < entries.Count; i++)
        {
            FlightEvent entry = entries[i];
            var row = new FlightEventRow(entry);
            Events.Add(row);

            if (i % stride != 0)
                continue;

            double fraction = Math.Clamp((entry.At - start).TotalSeconds / seconds, 0, 1);
            Markers.Add(new SessionMarker(
                fraction * ChartWidth,
                row.Severity,
                entry.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                $"{row.KindText} · {entry.Message}"));
        }

        EventsSummary = Events.Count == 1
            ? "1 recorded event"
            : $"{Events.Count.ToString(CultureInfo.InvariantCulture)} recorded events";
    }

    private static string FormatDuration(TimeSpan duration)
    {
        if (duration < TimeSpan.Zero)
            duration = TimeSpan.Zero;

        return duration.TotalHours >= 1
            ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}"
            : $"{duration.Minutes:00}:{duration.Seconds:00}";
    }
}

/// <summary>One vertical event tick on the session altitude chart.</summary>
public sealed record SessionMarker(double X, string Severity, string TimeText, string ToolTip);
