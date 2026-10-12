using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using Gcs.Core.Models;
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
/// Designer L2290-2873):
///
///   top-left     ALTITUDE    Altitude / Payload 1 Altitude / Payload 2 Altitude / GPS Altitude
///   top-right    TEMPERATURE Temperature / Payload 1 Temperature / Payload 2 Temperature
///   bottom-left  VOLTAGE     voltage (single series)
///   bottom-right ROTATION    Payload 1 Rotation Rate / Payload 2 Rotation Rate
///
/// Parity details: series names and colors (#FF9933 / #EA4335 / #4285F4 / #34A853),
/// axis titles (Second, Meters, °Celcius, Volt, rpm), line width 2.5 without point
/// symbols, x/y min 0 with auto max, and a rolling window of MaxPointsPerSeries
/// points per series. Legend chip formats mirror the legacy legend formats
/// ({0:000.0} m, {0:00.0} °C, {0:0.00} Volt, {0:0000} rpm) rendered with the
/// invariant culture (same convention as FlightDataViewModel - the base GUI showed
/// comma decimals on comma-decimal locales while parsing with '.').
///
/// Deviation from the legacy GUI, on purpose: the ZedGraph code advanced x with a
/// fixed step per packet (timer += 4; x = timer * 20 / 300 ≈ 0.267 s per frame), so
/// the "Second" axis only matched wall time at the ideal 300/20 Hz frame rate. Here
/// x is the real elapsed time since the first accepted packet - same visual result,
/// honest axis.
///
/// FrameAccepted is raised on background threads (serial reader, replay timer), so
/// every packet is marshalled to the UI thread with a single BeginInvoke that updates
/// all ten series and all ten legend chips at once. No timers: LiveCharts throttles
/// its own repaints.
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

    // ----- Omega light theme (Brush.Border #e2e5ea grid, Brush.Muted #5b6470 text) -----
    private static readonly SKColor GridColor = SKColor.Parse("#E2E5EA");
    private static readonly SKColor AxisTextColor = SKColor.Parse("#5B6470");

    private readonly GcsAppServices _services;
    private readonly Stopwatch _clock = new();
    private bool _disposed;

    // ----- rolling point buffers (one per series, 10 total) ---------------
    private readonly PointBuffer _containerAltitude = new();
    private readonly PointBuffer _payload1Altitude = new();
    private readonly PointBuffer _payload2Altitude = new();
    private readonly PointBuffer _gpsAltitude = new();
    private readonly PointBuffer _containerTemperature = new();
    private readonly PointBuffer _payload1Temperature = new();
    private readonly PointBuffer _payload2Temperature = new();
    private readonly PointBuffer _containerVoltage = new();
    private readonly PointBuffer _payload1RotationRate = new();
    private readonly PointBuffer _payload2RotationRate = new();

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

        // Chart 1 - altitude (4 series).
        AltitudeSeries = new ISeries[]
        {
            MakeSeries(_containerAltitude, "Altitude", Orange),
            MakeSeries(_payload1Altitude, "Payload 1 Altitude", Red),
            MakeSeries(_payload2Altitude, "Payload 2 Altitude", Blue),
            MakeSeries(_gpsAltitude, "GPS Altitude", Green),
        };

        // Chart 2 - temperature (3 series).
        TemperatureSeries = new ISeries[]
        {
            MakeSeries(_containerTemperature, "Temperature", Orange),
            MakeSeries(_payload1Temperature, "Payload 1 Temperature", Red),
            MakeSeries(_payload2Temperature, "Payload 2 Temperature", Blue),
        };

        // Chart 3 - voltage (single series, legacy name is lowercase "voltage").
        VoltageSeries = new ISeries[]
        {
            MakeSeries(_containerVoltage, "voltage", Orange),
        };

        // Chart 4 - rotation rate (2 series).
        RotationRateSeries = new ISeries[]
        {
            MakeSeries(_payload1RotationRate, "Payload 1 Rotation Rate", Red),
            MakeSeries(_payload2RotationRate, "Payload 2 Rotation Rate", Blue),
        };

        // One axis instance per chart: LiveCharts axes must not be shared between
        // chart controls. Legacy titles kept verbatim, including the "Celcius" typo.
        AltitudeXAxes = new[] { MakeXAxis() };
        AltitudeYAxes = new[] { MakeYAxis("Meters") };
        TemperatureXAxes = new[] { MakeXAxis() };
        TemperatureYAxes = new[] { MakeYAxis("°Celcius") };
        VoltageXAxes = new[] { MakeXAxis() };
        VoltageYAxes = new[] { MakeYAxis("Volt") };
        RotationRateXAxes = new[] { MakeXAxis() };
        RotationRateYAxes = new[] { MakeYAxis("rpm") };

        _services.FrameAccepted += OnFrameAccepted;
    }

    // ----- chart model (bound by GraphView) -------------------------------

    public ISeries[] AltitudeSeries { get; }

    public ISeries[] TemperatureSeries { get; }

    public ISeries[] VoltageSeries { get; }

    public ISeries[] RotationRateSeries { get; }

    public Axis[] AltitudeXAxes { get; }

    public Axis[] AltitudeYAxes { get; }

    public Axis[] TemperatureXAxes { get; }

    public Axis[] TemperatureYAxes { get; }

    public Axis[] VoltageXAxes { get; }

    public Axis[] VoltageYAxes { get; }

    public Axis[] RotationRateXAxes { get; }

    public Axis[] RotationRateYAxes { get; }

    // ----- legend chip strings (legacy legend formats) --------------------

    [ObservableProperty]
    private string altitudeValue = "000.0";

    [ObservableProperty]
    private string payload1AltitudeValue = "000.0";

    [ObservableProperty]
    private string payload2AltitudeValue = "000.0";

    [ObservableProperty]
    private string gpsAltitudeValue = "000.0";

    [ObservableProperty]
    private string temperatureValue = "00.0";

    [ObservableProperty]
    private string payload1TemperatureValue = "00.0";

    [ObservableProperty]
    private string payload2TemperatureValue = "00.0";

    [ObservableProperty]
    private string voltageValue = "0.00";

    [ObservableProperty]
    private string payload1RotationRateValue = "0000";

    [ObservableProperty]
    private string payload2RotationRateValue = "0000";

    // ----- updates --------------------------------------------------------

    private void OnFrameAccepted(object? sender, TelemetryPacket packet)
    {
        // Serial reader and replay timer raise this on background threads.
        // One dispatcher hop per packet updates every series and chip together.
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() => Apply(packet));
    }

    private void Apply(TelemetryPacket packet)
    {
        if (_disposed)
            return;

        if (!_clock.IsRunning)
            _clock.Start();

        double x = _clock.Elapsed.TotalSeconds;
        ContainerTelemetry container = packet.Container;
        PayloadTelemetry sp1 = packet.Sp1;
        PayloadTelemetry sp2 = packet.Sp2;

        // Chart 1 - altitude: container / payload 1 / payload 2 / GPS.
        _containerAltitude.Push(x, container.Altitude);
        _payload1Altitude.Push(x, sp1.Altitude);
        _payload2Altitude.Push(x, sp2.Altitude);
        _gpsAltitude.Push(x, container.GpsAltitude);

        // Chart 2 - temperature: container / payload 1 / payload 2.
        _containerTemperature.Push(x, container.Temperature);
        _payload1Temperature.Push(x, sp1.Temperature);
        _payload2Temperature.Push(x, sp2.Temperature);

        // Chart 3 - voltage: container.
        _containerVoltage.Push(x, container.Voltage);

        // Chart 4 - rotation rate: payload 1 / payload 2 (the parser already
        // stores the absolute value, matching base Form1.cs).
        _payload1RotationRate.Push(x, sp1.RotationRate);
        _payload2RotationRate.Push(x, sp2.RotationRate);

        // Legend chips, refreshed with the same formats as the legacy legend.
        AltitudeValue = F(container.Altitude, "000.0");
        Payload1AltitudeValue = F(sp1.Altitude, "000.0");
        Payload2AltitudeValue = F(sp2.Altitude, "000.0");
        GpsAltitudeValue = F(container.GpsAltitude, "000.0");

        TemperatureValue = F(container.Temperature, "00.0");
        Payload1TemperatureValue = F(sp1.Temperature, "00.0");
        Payload2TemperatureValue = F(sp2.Temperature, "00.0");

        VoltageValue = F(container.Voltage, "0.00");

        Payload1RotationRateValue = F(sp1.RotationRate, "0000");
        Payload2RotationRateValue = F(sp2.RotationRate, "0000");
    }

    // ----- chart building blocks -----------------------------------------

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

    /// <summary>Y axis: legacy title, min 0, auto max, subtle grid.</summary>
    private static Axis MakeYAxis(string name) => new()
    {
        Name = name,
        NamePaint = NamePaint(),
        NameTextSize = 12d,
        LabelsPaint = LabelPaint(),
        TextSize = 11d,
        SeparatorsPaint = GridPaint(),
        ShowSeparatorLines = true,
        MinLimit = 0d,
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

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _services.FrameAccepted -= OnFrameAccepted;
        _clock.Stop();
    }
}
