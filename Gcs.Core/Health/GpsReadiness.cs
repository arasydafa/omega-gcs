using System.Globalization;

namespace Gcs.Core.Health;

/// <summary>What preflight knows about the position source.</summary>
/// <param name="Source">Stream that reports position; null for a single-frame mission.</param>
/// <param name="SourceIsPrimary">True when the vehicle that drives the station reports it.</param>
/// <param name="Age">Time since its last live frame; null when never heard.</param>
public readonly record struct GpsInput(
    bool MissionHasPosition,
    string? Source,
    bool SourceIsPrimary,
    TimeSpan? Age,
    bool HasFix,
    bool ReportsSatellites,
    int Satellites);

/// <summary>State is "ok", "warn" or "bad". Only "bad" stops a flight from starting.</summary>
public readonly record struct GpsVerdict(string State, string Detail);

public static class GpsReadiness
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(3);

    public static GpsVerdict Evaluate(GpsInput input, int minimumSatellites)
    {
        if (!input.MissionHasPosition)
            return new("ok", "This mission reports no position");

        // A second source may be stowed and silent by design until release, so its
        // missing fix is shown but does not hold the flight back.
        string problem = input.SourceIsPrimary ? "bad" : "warn";
        string prefix = input.Source is { } name ? name + ": " : string.Empty;

        if (input.Age is not { } age)
            return new(problem, prefix + "no GPS frame yet");

        if (age > MaxAge)
            return new(problem, prefix + string.Create(
                CultureInfo.InvariantCulture, $"last frame {age.TotalSeconds:0} s ago"));

        string satellites = input.ReportsSatellites ? $"{input.Satellites} satellites · " : string.Empty;
        if (!input.HasFix)
            return new(problem, prefix + satellites + "no fix");

        bool enough = !input.ReportsSatellites || input.Satellites >= minimumSatellites;
        return new(enough ? "ok" : problem, prefix + satellites + "fix");
    }
}
