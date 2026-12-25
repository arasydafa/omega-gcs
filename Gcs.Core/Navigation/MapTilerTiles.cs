namespace Gcs.Core.Navigation;

/// <summary>The three 2D map styles the station offers.</summary>
public enum MapTilerStyle
{
    Street,
    Satellite,
    Terrain,
}

/// <summary>
/// Address of a 256 px raster tile on MapTiler Cloud. The address carries the operator's API
/// key, so it must never reach a log, an alarm or an exception message.
/// </summary>
public static class MapTilerTiles
{
    public static string Url(MapTilerStyle style, long x, long y, int zoom, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);

        var (map, extension) = style switch
        {
            MapTilerStyle.Street => ("streets-v4", "png"),
            MapTilerStyle.Terrain => ("outdoor-v4", "png"),
            _ => ("satellite-v4", "jpg"),
        };

        return FormattableString.Invariant(
            $"https://api.maptiler.com/maps/{map}/256/{zoom}/{x}/{y}.{extension}?key={Uri.EscapeDataString(key.Trim())}");
    }
}
