using System.Text;
using System.Text.Json;
using Gcs.Core.Navigation;

namespace Gcs.Logging;

/// <summary>Persists the operator reference route as JSON. Never throws.</summary>
public static class RouteStore
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private static readonly JsonSerializerOptions ReadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static IReadOnlyList<RouteWaypoint> Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return Array.Empty<RouteWaypoint>();

        try
        {
            RouteWaypoint[]? points = JsonSerializer.Deserialize<RouteWaypoint[]>(
                File.ReadAllText(path), ReadOptions);

            return points is null
                ? Array.Empty<RouteWaypoint>()
                : points.Where(IsUsable).ToArray();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return Array.Empty<RouteWaypoint>();
        }
    }

    public static bool Save(string path, IReadOnlyList<RouteWaypoint> route, out string? error)
    {
        try
        {
            string? parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);

            string temp = path + ".tmp";
            File.WriteAllText(
                temp,
                JsonSerializer.Serialize(route.Where(IsUsable).ToArray(), WriteOptions),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            File.Move(temp, path, overwrite: true);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool IsUsable(RouteWaypoint point)
        => point is not null
           && point.Latitude is >= -90 and <= 90
           && point.Longitude is >= -180 and <= 180
           && !double.IsNaN(point.Latitude)
           && !double.IsNaN(point.Longitude);
}
