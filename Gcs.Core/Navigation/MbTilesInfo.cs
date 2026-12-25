using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;

namespace Gcs.Core.Navigation;

/// <summary>What a raster MBTiles file says about itself.</summary>
public sealed record MbTilesInfo(string Name, int MinZoom, int MaxZoom, string Attribution)
{
    /// <summary>MBTiles counts rows from the south (TMS); web maps count from the north.</summary>
    public static long FlipRow(long y, int zoom) => (1L << zoom) - 1 - y;

    /// <summary>Reads the metadata table; refuses vector tiles, which this map cannot draw.</summary>
    /// <param name="zooms">Lowest and highest zoom present in the tiles table.</param>
    public static MbTilesInfo From(IReadOnlyDictionary<string, string> metadata, (int Min, int Max) zooms)
    {
        string Value(string key) => metadata.TryGetValue(key, out string? value) ? value.Trim() : string.Empty;

        string format = Value("format").ToLowerInvariant();
        if (format is "pbf" or "mvt")
            throw new InvalidDataException("This file holds vector tiles. Export raster (PNG or JPG) tiles instead.");

        int Zoom(string key, int fallback)
            => int.TryParse(Value(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int zoom)
                ? zoom : fallback;

        return new MbTilesInfo(
            Value("name"),
            Zoom("minzoom", zooms.Min),
            Zoom("maxzoom", zooms.Max),
            // Attribution is often HTML; only its words are shown.
            WebUtility.HtmlDecode(Regex.Replace(Value("attribution"), "<[^>]*>", string.Empty)).Trim());
    }
}
