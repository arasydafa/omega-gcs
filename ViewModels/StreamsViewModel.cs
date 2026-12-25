using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Core.Navigation;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using SkiaSharp;
using Omega_Ground_Control_Station.Services;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>One named value on a stream card.</summary>
public sealed partial class StreamRow : ObservableObject
{
    public StreamRow(string name, string unit) => (Name, Unit) = (name, unit);

    public string Name { get; }

    public string Unit { get; }

    [ObservableProperty]
    private string value = "—";

    /// <summary>"ok", "warn" or "danger", from the profile's limits.</summary>
    [ObservableProperty]
    private string severity = FieldLimits.OkSeverity;
}

/// <summary>The history of one numeric field.</summary>
public sealed class StreamChart
{
    /// <summary>Points kept per chart, ten minutes at 1 Hz.</summary>
    private const int Capacity = 600;

    private readonly ObservableCollection<ObservablePoint> _points = new();

    /// <summary>A chart fed by the station instead of by a frame column.</summary>
    public StreamChart(string name, string unit) : this(new StreamField { Name = name, Unit = unit }, -1)
    {
    }

    public StreamChart(StreamField field, int column)
    {
        Column = column;
        Title = field.Unit.Length > 0 ? $"{field.Name} ({field.Unit})" : field.Name;
        Series =
        [
            new LineSeries<ObservablePoint>
            {
                Name = field.Name,
                Values = _points,
                Stroke = new SolidColorPaint(SKColors.DarkBlue, 3f),
                Fill = null,
                GeometryFill = null,
                GeometryStroke = null,
                GeometrySize = 0d,
                LineSmoothness = 0d,
            },
        ];
        // No fixed minimum: altitude, acceleration and longitude can all be negative.
        XAxes = [new Axis { TextSize = 19d, Labeler = static v => v.ToString("0.#", CultureInfo.InvariantCulture) }];
        YAxes = [new Axis { TextSize = 19d, Labeler = static v => v.ToString("0.###", CultureInfo.InvariantCulture) }];
    }

    /// <summary>Position of the field's value in the frame's value list.</summary>
    public int Column { get; }

    public string Title { get; }

    public ISeries[] Series { get; }

    public Axis[] XAxes { get; }

    public Axis[] YAxes { get; }

    public IReadOnlyList<ObservablePoint> Points => _points;

    public void Push(double seconds, double value)
    {
        _points.Add(new ObservablePoint(seconds, value));
        if (_points.Count > Capacity)
            _points.RemoveAt(0);
    }
}

/// <summary>The latest frame and the plotted history of one stream.</summary>
public sealed partial class StreamCard : ObservableObject
{
    public StreamCard(StreamDefinition definition, bool isPrimary)
    {
        Name = definition.Name;
        Role = isPrimary ? "PRIMARY" : "SECONDARY";
        var rows = definition.Fields
            .OrderBy(column => column.Index)
            .Select(column => new StreamRow(column.Name, column.Unit))
            .ToList();
        Rows = rows;

        // Counters, identifiers and coordinates are read, not plotted; position is on the map.
        Charts = definition.Fields
            .OrderBy(column => column.Index)
            .Select((column, position) => (column, position))
            .Where(item => item.column.IsNumeric && item.column.Role is not (
                FieldRoles.TeamId or FieldRoles.PacketCount or FieldRoles.Latitude or FieldRoles.Longitude))
            .Select(item => new StreamChart(item.column, item.position))
            .ToList();

        bool Declares(params string[] roles) => roles.All(role => definition.Fields.Any(f => f.Role == role));

        if (!Declares(FieldRoles.AccelX, FieldRoles.AccelY, FieldRoles.AccelZ))
            return;

        string[] names = Declares(FieldRoles.MagX, FieldRoles.MagY, FieldRoles.MagZ)
            ? ["ROLL (estimated)", "PITCH (estimated)", "HEADING (estimated)"]
            : ["ROLL (estimated)", "PITCH (estimated)"];
        _attitude = names.Select(name => (new StreamRow(name, "deg"), new StreamChart(name, "deg"))).ToList();
        rows.AddRange(_attitude.Select(item => item.Row));
        // First, so orientation is not buried under the raw sensor charts.
        Charts = _attitude.Select(item => item.Chart).Concat(Charts).ToList();
    }

    private readonly List<(StreamRow Row, StreamChart Chart)> _attitude = new();

    private void ApplyAttitude(TelemetryPacket packet, double seconds)
    {
        (double, double, double)? Vector(string x, string y, string z)
            => packet.Roles.TryGetValue(x, out StreamValue? a) && a.Number is { } i
                && packet.Roles.TryGetValue(y, out StreamValue? b) && b.Number is { } j
                && packet.Roles.TryGetValue(z, out StreamValue? c) && c.Number is { } k
                    ? (i, j, k)
                    : null;

        AttitudeEstimate? estimate = Vector(FieldRoles.AccelX, FieldRoles.AccelY, FieldRoles.AccelZ) is { } accel
            ? Attitude.Estimate(accel, Vector(FieldRoles.MagX, FieldRoles.MagY, FieldRoles.MagZ))
            : null;
        double?[] values = [estimate?.Roll, estimate?.Pitch, estimate?.Heading];

        for (int i = 0; i < _attitude.Count; i++)
        {
            _attitude[i].Row.Value = values[i] is { } shown
                ? shown.ToString("0.0", CultureInfo.InvariantCulture)
                : "—";
            if (values[i] is { } plotted)
                _attitude[i].Chart.Push(seconds, plotted);
        }
    }

    public IReadOnlyList<StreamChart> Charts { get; }

    private DateTimeOffset? _firstAt;

    public string Name { get; }

    public string Role { get; }

    public IReadOnlyList<StreamRow> Rows { get; }

    public long Frames { get; private set; }

    private bool _replay;

    public DateTimeOffset? LastAt { get; private set; }

    [ObservableProperty]
    private string status = "No frames yet";

    public void Apply(TelemetryPacket packet, IReadOnlyList<FieldLimit>? limits = null)
    {
        IReadOnlyList<LimitAlarm> alarms = FieldLimits.Evaluate(limits ?? [], packet);

        for (int i = 0; i < Rows.Count && i < packet.Values.Count; i++)
        {
            string text = packet.Values[i].Text;
            Rows[i].Value = text.Length > 0 ? text : "—";
            Rows[i].Severity = alarms.FirstOrDefault(alarm => string.Equals(
                alarm.Field, Rows[i].Name, StringComparison.OrdinalIgnoreCase))?.Severity ?? FieldLimits.OkSeverity;
        }

        Frames++;
        _replay = packet.Origin == TelemetryOrigin.Replay;
        LastAt = packet.ReceivedAt;
        _firstAt ??= packet.ReceivedAt;
        double seconds = (packet.ReceivedAt - _firstAt.Value).TotalSeconds;

        foreach (StreamChart chart in Charts)
        {
            if (chart.Column >= 0 && chart.Column < packet.Values.Count
                && packet.Values[chart.Column].Number is { } number)
            {
                chart.Push(seconds, number);
            }
        }

        if (_attitude.Count > 0)
            ApplyAttitude(packet, seconds);

        Refresh(DateTimeOffset.UtcNow);
    }

    public void Refresh(DateTimeOffset now)
    {
        if (LastAt is { } at)
            Status = _replay
                ? $"Replay · {Frames} frames"
                : $"{Frames} frames · {Math.Max(0, (int)(now - at).TotalSeconds)} s ago";
    }
}

/// <summary>
/// Every stream of the active profile side by side, so a second source is visible even
/// though the main readouts follow only the first one.
/// </summary>
public sealed partial class StreamsViewModel : ObservableObject, IDisposable
{
    private readonly GcsAppServices _services;
    private readonly DispatcherTimer _age;

    public StreamsViewModel(GcsAppServices services)
    {
        _services = services;
        _services.StreamFrameAccepted += OnFrame;
        _services.ProfileChanged += OnProfileChanged;
        _services.HistoryReset += OnProfileChanged;
        _age = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _age.Tick += (_, _) =>
        {
            foreach (StreamCard card in Streams)
                card.Refresh(DateTimeOffset.UtcNow);
        };
        _age.Start();
        Rebuild();
    }

    public ObservableCollection<StreamCard> Streams { get; } = new();

    public bool HasStreams => Streams.Count > 0;

    public void Apply(TelemetryPacket packet)
        => Streams.FirstOrDefault(card => card.Name == packet.Stream)?.Apply(packet, _services.Profile.Limits);

    public void Dispose()
    {
        _age.Stop();
        _services.StreamFrameAccepted -= OnFrame;
        _services.ProfileChanged -= OnProfileChanged;
        _services.HistoryReset -= OnProfileChanged;
    }

    private void OnFrame(object? sender, TelemetryPacket packet)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));

    private void OnProfileChanged(object? sender, EventArgs e) => Rebuild();

    private void Rebuild()
    {
        Streams.Clear();
        IReadOnlyList<StreamDefinition> definitions = _services.Profile.Streams;

        for (int i = 0; i < definitions.Count; i++)
            Streams.Add(new StreamCard(definitions[i], isPrimary: i == 0));

        OnPropertyChanged(nameof(HasStreams));
    }
}
