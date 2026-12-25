using System.Globalization;

namespace Gcs.Core.Navigation;

/// <summary>
/// Climb or descent rate over the last few seconds of vehicle time. Arrival time is not
/// used: a radio that delivers two frames together would invent a huge rate.
/// </summary>
public sealed class VerticalRate
{
    private const double MinimumSpan = 1;
    private const double MaximumSpan = 3;

    private readonly List<(double Seconds, double Altitude)> _samples = new();

    public void Reset() => _samples.Clear();

    /// <summary>Metres per second, or null until a second of history exists.</summary>
    public double? Add(string missionTime, double altitude)
    {
        if (Seconds(missionTime) is not { } now)
            return null;

        // The vehicle clock restarted.
        if (_samples.Count > 0 && now < _samples[^1].Seconds)
            _samples.Clear();

        _samples.Add((now, altitude));
        while (_samples.Count > 2 && now - _samples[1].Seconds >= MinimumSpan)
            _samples.RemoveAt(0);

        (double then, double before) = _samples[0];
        double span = now - then;
        return span >= MinimumSpan && span <= MaximumSpan ? (altitude - before) / span : null;
    }

    /// <summary>Accepts plain seconds or hh:mm:ss with optional fraction.</summary>
    private static double? Seconds(string text)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds))
            return double.IsFinite(seconds) ? seconds : null;

        return text.Contains(':') && TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out TimeSpan time)
            ? time.TotalSeconds
            : null;
    }
}
