using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Core.Units;
using LiveChartsCore;
using LiveChartsCore.Defaults;
using LiveChartsCore.SkiaSharpView;
using LiveChartsCore.SkiaSharpView.Painting;
using Omega_Ground_Control_Station.Services;
using SkiaSharp;

namespace Omega_Ground_Control_Station.ViewModels;

/// <summary>
/// Graph tab: four LiveCharts2 line charts (altimeter, temperature, voltage, rotation
/// rate) ported from the legacy ZedGraph graph (Form1.cs Graph_Load L914-1092,
/// Designer L2290-2873), plus an optional fifth card:
///
///   top-left     ALTITUDE    Altitude / one series per payload / GPS Altitude
///   top-right    TEMPERATURE Temperature / one series per payload
///   bottom-left  VOLTAGE     voltage (single series)
///   bottom-right ROTATION    one series per payload (the container has no rotation)
///   full-width   CUSTOM      one series per numeric custom field the profile declares
///                            (card collapsed when there are none — the legacy 2x2)
///
/// Topology is profile-driven: payload series, legend chips and their colors come from
/// the mission profile (0..N payloads), never from hard-coded slot names. The first two
/// payload colors keep the legacy red / blue; further payloads cycle a fixed palette.
///
/// Parity details: series names and colors (#FF9933 / #EA4335 / #4285F4 / #34A853 for
/// container / legacy payload 1 / legacy payload 2 / GPS), axis titles (Second, Meters,
/// °Celcius, Volt, rpm), line width 2.5 without point symbols, x/y min 0 with auto max,
/// and a rolling window of MaxPointsPerSeries points per series. Legend chip formats
/// mirror the legacy legend formats ({0:000.0} m, {0:00.0} °C, {0:0.00} Volt, {0:0000}
/// rpm) rendered with the invariant culture (same convention as FlightDataViewModel -
/// the base GUI shows comma decimals on comma-decimal locales while parsing with '.').
///
/// Deviation from the legacy GUI, on purpose: the ZedGraph code advanced x with a
/// fixed step per packet (timer += 4; x = timer * 20 / 300 ≈ 0.267 s per frame), so
/// the "Second" axis only matched wall time at the ideal 300/20 Hz frame rate. Here
/// x is the real elapsed time since the first accepted packet - same visual result,
/// honest axis.
///
/// FrameAccepted is raised on background threads (serial reader, replay timer), so
/// every packet is marshalled to the UI thread with a single BeginInvoke that updates
/// all series and all legend chips at once. No timers: LiveCharts throttles its own
/// repaints.
/// </summary>
public sealed partial class GraphViewModel : ObservableObject, IDisposable
{
    /// <summary>Rolling window: at most this many points per series (legacy parity).</summary>
    public const int MaxPointsPerSeries = 1000;

    // ----- legacy series palette (ZedGraph) -------------------------------
    private static readonly SKColor Orange = SKColor.Parse("#FF9933");
    private static readonly SKColor Red = SKColor.Parse("#EA4335");
    private static readonly SKColor Blue = SKColor.Parse("#4285F4");
    private static readonly SKColor Green = SKColor.Parse("#34A853");

    /// <summary>
    /// Colors for payload series in profile order: the first two stay legacy red/blue
    /// so the classic two-payload mission renders exactly like the base GUI; beyond
    /// that the palette cycles (a duplicate color only happens past six payloads and
    /// is disambiguated by the legend tooltip).
    /// </summary>
    private static readonly string[] PayloadColors =
        ["#EA4335", "#4285F4", "#9C27B0", "#00ACC1", "#F9AB00", "#E91E63"];

    // ----- Theme contract: grid and axis text follow the active palette -----
    // Resolved from the theme dictionary merged at startup; the fallbacks are the
    // light values, so a chart built without an Application still renders.
    private static SKColor GridColor => ThemeColor("Brush.Border", "#E2E5EA");

    private static SKColor AxisTextColor => ThemeColor("Brush.Muted", "#5B6470");

    private static SKColor ThemeColor(string key, string fallback)
        => Application.Current?.TryFindResource(key) is System.Windows.Media.SolidColorBrush brush
            ? new SKColor(brush.Color.R, brush.Color.G, brush.Color.B, brush.Color.A)
            : SKColor.Parse(fallback);

    private readonly GcsAppServices _services;
    private readonly Stopwatch _clock = new();
    private bool _disposed;

    // ----- rolling point buffers -----------------------------------------
    private readonly PointBuffer _containerAltitude = new();
    private readonly PointBuffer _gpsAltitude = new();
    private readonly PointBuffer _containerTemperature = new();
    private readonly PointBuffer _containerVoltage = new();
    private PointBuffer[] _payloadAltitude = [];
    private PointBuffer[] _payloadTemperature = [];
    private PointBuffer[] _payloadRotationRate = [];

    // ----- profile-declared custom fields (one shared CUSTOM FIELDS chart) --
    private CustomSeriesSpec[] _customSpecs = [];
    private PointBuffer[] _customBuffers = [];
    private LegendChip[] _customChips = [];

    // ----- legend chip instances (also referenced by the collections) -----
    private readonly LegendChip _altitudeChip;
    private readonly LegendChip _gpsChip;
    private readonly LegendChip _temperatureChip;
    private readonly LegendChip _voltageChip;
    private LegendChip[] _payloadAltitudeChips = [];
    private LegendChip[] _payloadTemperatureChips = [];
    private LegendChip[] _payloadRotationChips = [];

    public GraphViewModel(GcsAppServices services)
    {
        _services = services;

        // Register the bundled JetBrains Mono as LiveCharts' GLOBAL text typeface.
        // A paint-level SKTypeface is deliberately not used: LiveCharts disposes the
        // native typeface of any non-global paint when its task completes
        // (SkiaPaint.DisposeTask), which poisons the instance still referenced by the
        // axis paints and crashes every subsequent label draw (NRE in
        // DrawingTextExtensions.Tokenize). The global typeface is exempt from that
        // disposal (IsGlobalSKTypeface), so axis tick labels, axis titles and any
        // tooltip/legend text all render in mono safely.
        ConfigureGlobalTypeface();

        // Legend chips: one collection per chart, in series order (container / payloads
        // / GPS). The chip carries the series color, the source icon, the unit and the
        // live value; the full name rides in the tooltip.
        AltitudeLegend = new ObservableCollection<LegendChip>();
        TemperatureLegend = new ObservableCollection<LegendChip>();
        VoltageLegend = new ObservableCollection<LegendChip>();
        RotationRateLegend = new ObservableCollection<LegendChip>();
        CustomLegend = new ObservableCollection<LegendChip>();

        UnitSystem units = _services.UnitSystem;

        _altitudeChip = new LegendChip("Altitude", Units.AltitudeUnit(units), "Icon.Box", "#FF9933", "000.0");
        _temperatureChip = new LegendChip("Temperature", Units.TemperatureUnit(units), "Icon.Box", "#FF9933", "00.0");
        _voltageChip = new LegendChip("Voltage", "Volt", "Icon.Box", "#FF9933", "0.00");
        _gpsChip = new LegendChip("GPS Altitude", Units.AltitudeUnit(units), "Icon.Gps", "#34A853", _services.Profile.Streams.Count > 0 ? "—" : "000.0");

        // Series, payload buffers and payload legend chips follow the mission profile
        // and are rebuilt in place when the operator swaps the profile live.
        RebuildFromProfile();

        // One axis instance per chart: LiveCharts axes must not be shared between
        // chart controls. Legacy titles kept verbatim, including the "Celcius" typo.
        AltitudeXAxes = new[] { MakeXAxis() };
        AltitudeYAxes = new[] { MakeYAxis(Units.AltitudeUnit(units)) };
        TemperatureXAxes = new[] { MakeXAxis() };
        TemperatureYAxes = new[] { MakeYAxis(Units.TemperatureUnit(units)) };
        VoltageXAxes = new[] { MakeXAxis() };
        VoltageYAxes = new[] { MakeYAxis("Volt") };
        RotationRateXAxes = new[] { MakeXAxis() };
        RotationRateYAxes = new[] { MakeYAxis("rpm") };

        // Custom fields carry per-field units (shown in the legend chips), so the
        // shared chart leaves its value axis untitled.
        CustomXAxes = new[] { MakeXAxis() };
        CustomYAxes = new[] { MakeYAxis(string.Empty) };

        _services.FrameAccepted += OnFrameAccepted;
        _services.ProfileChanged += OnProfileChanged;
        _services.StreamFrameAccepted += OnStreamFrame;
        _services.UnitsChanged += OnUnitsChanged;
    }

    /// <summary>
    /// Rebuilds every profile-derived part of the chart model - payload buffers,
    /// series, legend chips and the shared CUSTOM FIELDS chart - from the active
    /// mission profile. Runs at construction and again after a live profile swap,
    /// always on the UI thread (the frame apply path hops there too, so arrays never
    /// change under an in-flight update). The fixed container / voltage / GPS chips
    /// keep their identity and live values; only the payload-derived parts follow.
    /// </summary>
    private void RebuildFromProfile()
    {
        // Nothing received under this profile yet: a stream mission shows no number.
        _gpsChip.Value = _services.Profile.Streams.Count > 0 ? "—" : "000.0";

        int payloadCount = _services.Profile.Payloads.Count;

        _payloadAltitude = new PointBuffer[payloadCount];
        _payloadTemperature = new PointBuffer[payloadCount];
        _payloadRotationRate = new PointBuffer[payloadCount];
        _payloadAltitudeChips = new LegendChip[payloadCount];
        _payloadTemperatureChips = new LegendChip[payloadCount];
        _payloadRotationChips = new LegendChip[payloadCount];

        for (int i = 0; i < payloadCount; i++)
        {
            _payloadAltitude[i] = new PointBuffer();
            _payloadTemperature[i] = new PointBuffer();
            _payloadRotationRate[i] = new PointBuffer();
        }

        AltitudeLegend.Clear();
        TemperatureLegend.Clear();
        RotationRateLegend.Clear();
        CustomLegend.Clear();

        AltitudeLegend.Add(_altitudeChip);
        TemperatureLegend.Add(_temperatureChip);

        for (int i = 0; i < payloadCount; i++)
        {
            string label = _services.Profile.Payloads[i].DisplayLabel(i);
            string color = PayloadColors[i % PayloadColors.Length];

            _payloadAltitudeChips[i] = new LegendChip($"{label} Altitude", Units.AltitudeUnit(_services.UnitSystem), "Icon.Dish", color, "000.0");
            _payloadTemperatureChips[i] = new LegendChip($"{label} Temperature", Units.TemperatureUnit(_services.UnitSystem), "Icon.Dish", color, "00.0");
            _payloadRotationChips[i] = new LegendChip($"{label} Rotation Rate", "rpm", "Icon.Dish", color, "0000");

            AltitudeLegend.Add(_payloadAltitudeChips[i]);
            TemperatureLegend.Add(_payloadTemperatureChips[i]);
            RotationRateLegend.Add(_payloadRotationChips[i]);
        }

        AltitudeLegend.Add(_gpsChip);

        // Chart 1 - altitude: container / one payload series each / GPS.
        var altitudeSeries = new List<ISeries>
        {
            MakeSeries(_containerAltitude, "Altitude", Orange),
        };

        for (int i = 0; i < payloadCount; i++)
        {
            altitudeSeries.Add(MakeSeries(
                _payloadAltitude[i],
                $"{_services.Profile.Payloads[i].DisplayLabel(i)} Altitude",
                PayloadColor(i)));
        }

        altitudeSeries.Add(MakeSeries(_gpsAltitude, "GPS Altitude", Green));
        AltitudeSeries = altitudeSeries.ToArray();

        // Chart 2 - temperature: container / one payload series each.
        var temperatureSeries = new List<ISeries>
        {
            MakeSeries(_containerTemperature, "Temperature", Orange),
        };

        for (int i = 0; i < payloadCount; i++)
        {
            temperatureSeries.Add(MakeSeries(
                _payloadTemperature[i],
                $"{_services.Profile.Payloads[i].DisplayLabel(i)} Temperature",
                PayloadColor(i)));
        }

        TemperatureSeries = temperatureSeries.ToArray();

        // Chart 3 - voltage (single series, legacy name is lowercase "voltage").
        VoltageSeries = new ISeries[]
        {
            MakeSeries(_containerVoltage, "voltage", Orange),
        };

        // Chart 4 - rotation rate: one series per payload (a container-only profile
        // declares none, so the chart honestly renders empty).
        var rotationSeries = new List<ISeries>();

        for (int i = 0; i < payloadCount; i++)
        {
            rotationSeries.Add(MakeSeries(
                _payloadRotationRate[i],
                $"{_services.Profile.Payloads[i].DisplayLabel(i)} Rotation Rate",
                PayloadColor(i)));
        }

        RotationRateSeries = rotationSeries.ToArray();

        // Chart 5 - CUSTOM FIELDS: one series per numeric custom field the mission
        // profile declares (container first, then payloads in order). Text fields are
        // not graphable — they ride the CSV grids instead. With no custom fields the
        // card stays collapsed and the tab renders exactly like the legacy 2x2.
        var customSpecs = new List<CustomSeriesSpec>();

        foreach (FieldBinding binding in _services.Profile.CustomContainerFields())
        {
            if (MissionProfile.ResolveKind(binding) == FieldKind.Text)
                continue;

            customSpecs.Add(new CustomSeriesSpec(
                IsContainer: true, PayloadIndex: -1, binding.Field,
                binding.DisplayLabel(), binding.Unit));
        }

        for (int i = 0; i < payloadCount; i++)
        {
            string payloadLabel = _services.Profile.Payloads[i].DisplayLabel(i);

            foreach (FieldBinding binding in _services.Profile.CustomPayloadFields(i))
            {
                if (MissionProfile.ResolveKind(binding) == FieldKind.Text)
                    continue;

                customSpecs.Add(new CustomSeriesSpec(
                    IsContainer: false, PayloadIndex: i, binding.Field,
                    $"{payloadLabel} {binding.DisplayLabel()}", binding.Unit));
            }
        }

        _customSpecs = customSpecs.ToArray();
        _customBuffers = new PointBuffer[_customSpecs.Length];
        _customChips = new LegendChip[_customSpecs.Length];

        var customSeries = new List<ISeries>(_customSpecs.Length);

        for (int i = 0; i < _customSpecs.Length; i++)
        {
            CustomSeriesSpec spec = _customSpecs[i];

            // First series keeps the container orange, the rest cycle the payload
            // palette so every line of the shared chart stays distinguishable.
            string color = i == 0 ? "#FF9933" : PayloadColors[(i - 1) % PayloadColors.Length];

            _customBuffers[i] = new PointBuffer();
            _customChips[i] = new LegendChip(
                spec.SeriesName,
                spec.Unit,
                spec.IsContainer ? "Icon.Box" : "Icon.Dish",
                color,
                "0.###");

            CustomLegend.Add(_customChips[i]);
            customSeries.Add(MakeSeries(_customBuffers[i], spec.SeriesName, SKColor.Parse(color)));
        }

        CustomSeries = customSeries.ToArray();
        HasCustomSeries = _customSpecs.Length > 0;

        // The views bind these arrays directly, so a live swap needs the change
        // notifications; the legend chips are observable collections and already
        // reported their Clear/Add burst.
        OnPropertyChanged(nameof(AltitudeSeries));
        OnPropertyChanged(nameof(TemperatureSeries));
        OnPropertyChanged(nameof(RotationRateSeries));
        OnPropertyChanged(nameof(CustomSeries));
        OnPropertyChanged(nameof(HasCustomSeries));
    }

    // ----- chart model (bound by GraphView) -------------------------------

    public ISeries[] AltitudeSeries { get; private set; } = [];

    public ISeries[] TemperatureSeries { get; private set; } = [];

    public ISeries[] VoltageSeries { get; private set; } = [];

    public ISeries[] RotationRateSeries { get; private set; } = [];

    public Axis[] AltitudeXAxes { get; }

    public Axis[] AltitudeYAxes { get; }

    public Axis[] TemperatureXAxes { get; }

    public Axis[] TemperatureYAxes { get; }

    public Axis[] VoltageXAxes { get; }

    public Axis[] VoltageYAxes { get; }

    public Axis[] RotationRateXAxes { get; }

    public Axis[] RotationRateYAxes { get; }

    /// <summary>One series per numeric custom field the mission profile declares (chart 5).</summary>
    public ISeries[] CustomSeries { get; private set; } = [];

    public Axis[] CustomXAxes { get; }

    public Axis[] CustomYAxes { get; }

    /// <summary>False hides the CUSTOM FIELDS card, restoring the legacy 2x2 layout.</summary>
    public bool HasCustomSeries { get; private set; }

    // ----- legend chips (one collection per chart, in series order) --------

    public ObservableCollection<LegendChip> AltitudeLegend { get; }

    public ObservableCollection<LegendChip> TemperatureLegend { get; }

    public ObservableCollection<LegendChip> VoltageLegend { get; }

    public ObservableCollection<LegendChip> RotationRateLegend { get; }

    public ObservableCollection<LegendChip> CustomLegend { get; }

    // ----- updates --------------------------------------------------------

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Serial reader and replay timer raise this on background threads.
        // One dispatcher hop per packet updates every series and chip together.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));
    }

    /// <summary>GPS altitude from a second source, when that one reports the position.</summary>
    private void OnStreamFrame(object? sender, TelemetryPacket packet)
    {
        if (packet.IsPrimary || !packet.SuppliesPosition || !packet.Has(FieldRoles.GpsAltitude))
            return;

        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;

            if (!_clock.IsRunning)
                _clock.Start();

            double altitude = Units.Altitude(packet.Container.GpsAltitude, _services.UnitSystem);
            _gpsAltitude.Push(_clock.Elapsed.TotalSeconds, altitude);
            _gpsChip.Value = Units.FormatAltitude(packet.Container.GpsAltitude, _services.UnitSystem);
        });
    }

    private void Apply(TelemetryPacket packet)
    {
        if (_disposed)
            return;

        if (!_clock.IsRunning)
            _clock.Start();

        double x = _clock.Elapsed.TotalSeconds;
        ContainerTelemetry container = packet.Container;
        UnitSystem units = _services.UnitSystem;

        // Container series + chips. Values are converted for display; the wire and logs
        // remain canonical metric.
        // A value the frame does not carry leaves its chart and chip as they were.
        if (packet.Has(FieldRoles.Altitude))
        {
            _containerAltitude.Push(x, Units.Altitude(container.Altitude, units));
            _altitudeChip.Value = Units.FormatAltitude(container.Altitude, units);
        }

        if (packet.Has(FieldRoles.Temperature))
        {
            _containerTemperature.Push(x, Units.Temperature(container.Temperature, units));
            _temperatureChip.Value = Units.FormatTemperature(container.Temperature, units);
        }

        if (packet.Has(FieldRoles.Voltage))
        {
            _containerVoltage.Push(x, container.Voltage);
            _voltageChip.Value = F(container.Voltage, "0.00");
        }

        if (packet.Has(FieldRoles.GpsAltitude))
        {
            _gpsAltitude.Push(x, Units.Altitude(container.GpsAltitude, units));
            _gpsChip.Value = Units.FormatAltitude(container.GpsAltitude, units);
        }

        // Payload series + chips; a short payload list (should not happen — the parser
        // emits one entry per schema block) just leaves the remaining charts at zero.
        for (int i = 0; i < _payloadAltitude.Length; i++)
        {
            PayloadTelemetry? payload = i < packet.Payloads.Count ? packet.Payloads[i] : null;
            double altitude = Units.Altitude(payload?.Altitude ?? 0, units);
            double temperature = Units.Temperature(payload?.Temperature ?? 0, units);

            // The parser already stores the rotation rate as an absolute value,
            // matching base Form1.cs.
            double rotationRate = payload?.RotationRate ?? 0;

            _payloadAltitude[i].Push(x, altitude);
            _payloadTemperature[i].Push(x, temperature);
            _payloadRotationRate[i].Push(x, rotationRate);

            _payloadAltitudeChips[i].Value = Units.FormatAltitude(payload?.Altitude ?? 0, units);
            _payloadTemperatureChips[i].Value = Units.FormatTemperature(payload?.Temperature ?? 0, units);
            _payloadRotationChips[i].Value = F(rotationRate, "0000");
        }

        // Custom fields: one lookup per declared series (tiny lists, once per frame).
        for (int i = 0; i < _customSpecs.Length; i++)
        {
            double value = CustomValue(packet, _customSpecs[i]);

            _customBuffers[i].Push(x, value);
            _customChips[i].Value = F(value, "0.###");
        }
    }

    /// <summary>Value of one custom field on this frame; 0 when the field is absent.</summary>
    private static double CustomValue(TelemetryPacket packet, CustomSeriesSpec spec)
    {
        IReadOnlyList<CustomFieldValue> source;

        if (spec.IsContainer)
        {
            source = packet.Container.CustomFields;
        }
        else if (spec.PayloadIndex >= 0 && spec.PayloadIndex < packet.Payloads.Count)
        {
            source = packet.Payloads[spec.PayloadIndex].CustomFields;
        }
        else
        {
            // Short payload list — same defensive rule as the fixed series above.
            return 0;
        }

        foreach (CustomFieldValue field in source)
        {
            if (string.Equals(field.Name, spec.FieldName, StringComparison.Ordinal))
                return field.IsNumeric ? field.Number : 0;
        }

        return 0;
    }

    // ----- chart building blocks -----------------------------------------

    private static SKColor PayloadColor(int index)
        => SKColor.Parse(PayloadColors[index % PayloadColors.Length]);

    private static LineSeries<ObservablePoint> MakeSeries(PointBuffer buffer, string name, SKColor color) => new()
    {
        Name = name,
        Values = buffer.Points,
        Stroke = new SolidColorPaint(color, 2.5f),
        Fill = null,            // line only, no area fill (legacy polyline)
        GeometryFill = null,    // no point symbols
        GeometryStroke = null,
        GeometrySize = 0d,
        LineSmoothness = 0d,    // straight segments
    };

    /// <summary>X axis: title "Second", min 0, auto max, subtle grid.</summary>
    private static Axis MakeXAxis() => new()
    {
        Name = "Second",
        NamePaint = NamePaint(),
        NameTextSize = 12d,
        LabelsPaint = LabelPaint(),
        TextSize = 11d,
        SeparatorsPaint = GridPaint(),
        ShowSeparatorLines = true,
        MinLimit = 0d,
        MaxLimit = null,
        Labeler = static v => v.ToString("0.#", CultureInfo.InvariantCulture),
    };

    /// <summary>
    /// Y axis: legacy title, auto range, subtle grid. No fixed minimum, so a temperature
    /// below zero or an altitude below the pad is drawn instead of clipped.
    /// </summary>
    private static Axis MakeYAxis(string name) => new()
    {
        Name = name,
        NamePaint = NamePaint(),
        NameTextSize = 12d,
        LabelsPaint = LabelPaint(),
        TextSize = 11d,
        SeparatorsPaint = GridPaint(),
        ShowSeparatorLines = true,
        MinLimit = null,
        MaxLimit = null,
        Labeler = static v => v.ToString("0.###", CultureInfo.InvariantCulture),
    };

    // NOTE: axis paints deliberately carry NO SKTypeface. LiveCharts disposes a
    // paint's native typeface when its draw task completes (SkiaPaint.DisposeTask),
    // which would poison the instance still referenced by every other cached paint
    // and crash the next label draw (NRE in DrawingTextExtensions.Tokenize). All
    // text renders through the global typeface registered in the constructor instead.
    private static SolidColorPaint LabelPaint() => new(AxisTextColor, 1f);

    private static SolidColorPaint NamePaint() => new(AxisTextColor, 1f);

    private static SolidColorPaint GridPaint() => new(GridColor, 1f);

    private static bool _typefaceConfigured;

    /// <summary>
    ///     Registers the bundled JetBrains Mono as LiveCharts' global default typeface,
    ///     once per process. The global typeface is exempt from LiveCharts' paint
    ///     disposal (IsGlobalSKTypeface), so axis titles, tick labels and tooltip /
    ///     legend text all render in mono safely.
    /// </summary>
    private static void ConfigureGlobalTypeface()
    {
        if (_typefaceConfigured)
        {
            return;
        }

        _typefaceConfigured = true;

        SKTypeface? mono = TryLoadMonoTypeface();
        if (mono is not null)
        {
            LiveCharts.Configure(config => config.HasTextSettings(new TextSettings { DefaultTypeface = mono }));
        }
    }

    private static SKTypeface? TryLoadMonoTypeface()
    {
        // The bundled TTFs are copied next to the exe (Assets/Fonts), so Skia loads
        // them from disk; the family is not installed system-wide. Called once to
        // register the global default typeface (never attached to individual paints).
        foreach (string file in new[] { "JetBrainsMono-Medium.ttf", "JetBrainsMono-Regular.ttf" })
        {
            try
            {
                string path = Path.Combine(AppContext.BaseDirectory, "Assets", "Fonts", file);
                if (!File.Exists(path))
                    continue;

                SKTypeface? typeface = SKTypeface.FromFile(path);
                if (typeface is not null)
                    return typeface;
            }
            catch
            {
                // Missing/unreadable font must never take the graph down.
            }
        }

        return null;
    }

    private static string F(double value, string format)
        => value.ToString(format, CultureInfo.InvariantCulture);

    /// <summary>
    /// Clears every series and restarts the time origin. Used when a session replay takes
    /// over the charts; the live history belongs to the previous flight, not this review.
    /// </summary>
    public void ResetSeries()
    {
        _clock.Restart();

        _containerAltitude.Points.Clear();
        _gpsAltitude.Points.Clear();
        _containerTemperature.Points.Clear();
        _containerVoltage.Points.Clear();

        foreach (PointBuffer buffer in _payloadAltitude)
            buffer.Points.Clear();
        foreach (PointBuffer buffer in _payloadTemperature)
            buffer.Points.Clear();
        foreach (PointBuffer buffer in _payloadRotationRate)
            buffer.Points.Clear();
        foreach (PointBuffer buffer in _customBuffers)
            buffer.Points.Clear();

        _altitudeChip.Value = "—";
        _gpsChip.Value = "—";
        _temperatureChip.Value = "—";
        _voltageChip.Value = "—";

        foreach (LegendChip chip in _payloadAltitudeChips)
            chip.Value = "—";
        foreach (LegendChip chip in _payloadTemperatureChips)
            chip.Value = "—";
        foreach (LegendChip chip in _payloadRotationChips)
            chip.Value = "—";
        foreach (LegendChip chip in _customChips)
            chip.Value = "—";
    }

    /// <summary>
    /// Bounded collection of points; LiveCharts subscribes to the
    /// ObservableCollection so every push/trim repaints without extra plumbing.
    /// </summary>
    private sealed class PointBuffer
    {
        public ObservableCollection<ObservablePoint> Points { get; } = new();

        public void Push(double x, double y)
        {
            while (Points.Count >= MaxPointsPerSeries)
                Points.RemoveAt(0);

            Points.Add(new ObservablePoint(x, y));
        }
    }

    /// <summary>One graphable custom field: where its value lives and how the chart names it.</summary>
    private sealed record CustomSeriesSpec(
        bool IsContainer,
        int PayloadIndex,
        string FieldName,
        string SeriesName,
        string Unit);

    /// <summary>
    /// The mission profile was swapped live: the payload-derived series, legend chips
    /// and CUSTOM FIELDS chart are rebuilt from the new profile. The charts keep their
    /// container / voltage / GPS history; payload charts start fresh, which is honest —
    /// the old payload series decoded the previous wire format.
    /// </summary>
    private void OnProfileChanged(object? sender, EventArgs e)
    {
        if (!_disposed)
            RebuildFromProfile();
    }

    private void OnUnitsChanged(object? sender, EventArgs e)
        => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed)
                return;

            ApplyUnitLabels();
            ResetSeries();
        });

    private void ApplyUnitLabels()
    {
        UnitSystem units = _services.UnitSystem;

        _altitudeChip.Unit = Units.AltitudeUnit(units);
        _temperatureChip.Unit = Units.TemperatureUnit(units);
        _gpsChip.Unit = Units.AltitudeUnit(units);

        foreach (LegendChip chip in _payloadAltitudeChips)
            chip.Unit = Units.AltitudeUnit(units);
        foreach (LegendChip chip in _payloadTemperatureChips)
            chip.Unit = Units.TemperatureUnit(units);

        AltitudeYAxes[0].Name = Units.AltitudeUnit(units);
        TemperatureYAxes[0].Name = Units.TemperatureUnit(units);
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.FrameAccepted -= OnFrameAccepted;
        _services.StreamFrameAccepted -= OnStreamFrame;
        _services.ProfileChanged -= OnProfileChanged;
        _services.UnitsChanged -= OnUnitsChanged;
        _clock.Stop();
    }
}

/// <summary>
/// One legend chip in a graph card: colored dot + source icon + live value + unit, all
/// tinted with the series color (the name rides in the tooltip so N payload chips stay
/// compact). Built by <see cref="GraphViewModel"/> in series order.
/// </summary>
public sealed partial class LegendChip : ObservableObject
{
    public LegendChip(string label, string unit, string iconKey, string colorHex, string value)
    {
        Label = label;
        Unit = unit;
        Color = colorHex;
        Brush = ColorBrush(colorHex);
        IconStyle = Application.Current?.TryFindResource(iconKey) as Style;
        Value = value;
    }

    /// <summary>Full series name, e.g. "Payload 1 Altitude" (tooltip text).</summary>
    public string Label { get; }

    /// <summary>Unit shown in the chip's series color ("m", "°C", "Volt", "rpm").</summary>
    [ObservableProperty]
    private string unit = string.Empty;

    /// <summary>Series color as a hex string (e.g. "#EA4335").</summary>
    public string Color { get; }

    /// <summary>Series color as a frozen brush (dot and unit tint).</summary>
    public System.Windows.Media.Brush Brush { get; }

    /// <summary>Source icon style ("Icon.Box" / "Icon.Dish" / "Icon.Gps").</summary>
    public Style? IconStyle { get; }

    /// <summary>Live value in the legacy legend format.</summary>
    [ObservableProperty]
    private string value = "0";

    private static System.Windows.Media.Brush ColorBrush(string hex)
    {
        if (System.Windows.Media.ColorConverter.ConvertFromString(hex)
            is not System.Windows.Media.Color color)
        {
            return System.Windows.Media.Brushes.Transparent;
        }

        var brush = new System.Windows.Media.SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }
}
