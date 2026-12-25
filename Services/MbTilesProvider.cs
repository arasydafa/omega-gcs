using GMap.NET;
using GMap.NET.MapProviders;
using GMap.NET.Projections;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// Serves the 2D map from the operator's MBTiles file. One instance, because GMap registers
/// providers globally; the file behind it is swapped. It bypasses GMap's tile cache, which
/// would otherwise keep showing an earlier file.
/// </summary>
public sealed class MbTilesProvider : GMapProvider
{
    public static readonly MbTilesProvider Instance = new() { MaxZoom = 22 };

    private GMapProvider[]? _overlays;

    private MbTilesProvider() => BypassCache = true;

    public MbTilesFile? File { get; set; }

    public override Guid Id { get; } = new("2f7c9a10-6b0e-4a3f-9d5e-1c84b7e2a460");

    public override string Name => "Offline file";

    public override PureProjection Projection => MercatorProjection.Instance;

    public override GMapProvider[] Overlays => _overlays ??= new GMapProvider[] { this };

    public override PureImage? GetTileImage(GPoint pos, int zoom)
        => File?.Tile(pos.X, pos.Y, zoom) is { } bytes ? GetTileImageFromArray(bytes) : null;
}
