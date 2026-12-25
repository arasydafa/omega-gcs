using System;
using System.IO;
using System.Net;
using System.Net.Http;
using Gcs.Core.Navigation;
using GMap.NET;
using GMap.NET.MapProviders;
using GMap.NET.Projections;

namespace Omega_Ground_Control_Station.Services;

/// <summary>
/// MapTiler raster tiles for the 2D map, used only when the operator has entered an API key.
/// One instance per style, each with its own id so the tile cache never mixes them with each
/// other or with Google's. GMap registers providers globally, hence the single instances.
/// </summary>
public sealed class MapTilerProvider(MapTilerStyle style, Guid id, string name) : GMapProvider
{
    public static readonly MapTilerProvider Street =
        new(MapTilerStyle.Street, new Guid("6c0b5e0e-3f57-4b43-9a55-0b7f3c1a9d11"), "MapTiler Streets");

    public static readonly MapTilerProvider Satellite =
        new(MapTilerStyle.Satellite, new Guid("8f1d2a47-5c0e-4d2b-b6a1-2e9c7a4f5b22"), "MapTiler Satellite");

    public static readonly MapTilerProvider Terrain =
        new(MapTilerStyle.Terrain, new Guid("b3a9c614-7d28-4f6e-8c35-91d4e0f2a733"), "MapTiler Outdoor");

    private static readonly HttpClient DefaultClient = CreateClient(new HttpClientHandler());

    private GMapProvider[]? _overlays;

    /// <summary>The operator's key; empty while MapTiler is not in use.</summary>
    public static string ApiKey { get; set; } = string.Empty;

    /// <summary>Transport for tile requests; replaced by tests.</summary>
    public static HttpClient Client { get; set; } = DefaultClient;

    /// <summary>Raised from a tile thread when MapTiler refuses the key.</summary>
    public static event Action? KeyRejected;

    public override Guid Id { get; } = id;

    public override string Name { get; } = name;

    public override PureProjection Projection => MercatorProjection.Instance;

    public override GMapProvider[] Overlays => _overlays ??= new GMapProvider[] { this };

    public static HttpClient CreateClient(HttpMessageHandler handler)
    {
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("OmegaGCS");
        return client;
    }

    public override PureImage? GetTileImage(GPoint pos, int zoom)
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
            return null;

        byte[] bytes;
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, MapTilerTiles.Url(style, pos.X, pos.Y, zoom, ApiKey));
            using var response = Client.Send(request);

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                KeyRejected?.Invoke();
            if (!response.IsSuccessStatusCode)
                throw new IOException($"MapTiler tile {zoom}/{pos.X}/{pos.Y} refused: {(int)response.StatusCode}.");

            using var buffer = new MemoryStream();
            response.Content.ReadAsStream().CopyTo(buffer);
            bytes = buffer.ToArray();
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            // No inner exception: its text could carry the address, and so the key.
            throw new IOException($"MapTiler tile {zoom}/{pos.X}/{pos.Y} could not be fetched.");
        }

        // The buffer is exposed because GMap writes it into its tile cache.
        var data = new MemoryStream(bytes, 0, bytes.Length, writable: false, publiclyVisible: true);
        var image = TileImageProxy.FromStream(data);
        if (image != null)
        {
            data.Position = 0;
            image.Data = data;
        }

        return image;
    }
}
