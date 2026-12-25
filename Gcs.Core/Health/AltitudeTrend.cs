namespace Gcs.Core.Health;

/// <summary>A point of the trend in the unit square: x from oldest to newest, y from lowest to highest.</summary>
public readonly record struct TrendPoint(double X, double Y);

/// <summary>The curve to draw; a new segment starts after every gap in the data.</summary>
public sealed record TrendShape(IReadOnlyList<IReadOnlyList<TrendPoint>> Segments, double Min, double Max)
{
    public static readonly TrendShape Empty = new(Array.Empty<IReadOnlyList<TrendPoint>>(), 0, 0);
}

/// <summary>The last couple of minutes of altitude, for the small curve on Operate.</summary>
public sealed class AltitudeTrend
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(2);

    /// <summary>
    /// The shortest silence drawn as a break rather than a straight line; a slow link needs
    /// longer, see <see cref="BreakAfter"/>.
    /// </summary>
    public static readonly TimeSpan Gap = TimeSpan.FromSeconds(3);

    private static readonly TimeSpan Resolution = TimeSpan.FromMilliseconds(200);

    private readonly List<(DateTimeOffset At, double Altitude)> _samples = new();

    public void Add(DateTimeOffset at, double altitude)
    {
        if (!double.IsFinite(altitude))
            return;

        // Fast links would pile up points that one pixel cannot show.
        if (_samples.Count > 1 && at - _samples[^2].At < Resolution)
            _samples[^1] = (at, altitude);
        else
            _samples.Add((at, altitude));

        int old = 0;
        while (old < _samples.Count && at - _samples[old].At > Window)
            old++;
        _samples.RemoveRange(0, old);
    }

    public void Clear() => _samples.Clear();

    /// <summary>Two and a half usual intervals, never less than <see cref="Gap"/>.</summary>
    private TimeSpan BreakAfter()
    {
        TimeSpan[] intervals = _samples.Zip(_samples.Skip(1), (a, b) => b.At - a.At).Order().ToArray();
        TimeSpan usual = intervals[(intervals.Length - 1) / 2] * 2.5;
        return usual > Gap ? usual : Gap;
    }

    public TrendShape Shape()
    {
        if (_samples.Count < 2)
            return TrendShape.Empty;

        double min = _samples.Min(sample => sample.Altitude);
        double max = _samples.Max(sample => sample.Altitude);
        double range = max - min;
        DateTimeOffset newest = _samples[^1].At;

        TimeSpan gap = BreakAfter();
        var segments = new List<IReadOnlyList<TrendPoint>>();
        var current = new List<TrendPoint>();
        DateTimeOffset previous = _samples[0].At;

        foreach ((DateTimeOffset at, double altitude) in _samples)
        {
            if (at - previous > gap && current.Count > 0)
            {
                segments.Add(current);
                current = new List<TrendPoint>();
            }

            double x = 1 - ((newest - at) / Window);
            double y = range > 0 ? (altitude - min) / range : 0.5;
            current.Add(new TrendPoint(x, y));
            previous = at;
        }

        segments.Add(current);
        return new TrendShape(segments, min, max);
    }
}
