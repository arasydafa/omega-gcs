using System.IO;
using System.Net;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GMap.NET;
using GMap.NET.WindowsPresentation;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;
using Xunit;

namespace Gcs.UiTests;

public class MapTilerProviderTests
{
    /// <summary>Answers tile requests without a network.</summary>
    internal sealed class FakeTiles(HttpStatusCode status, bool unreachable = false) : HttpMessageHandler
    {
        public string? LastUrl { get; private set; }

        protected override HttpResponseMessage Send(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUrl = request.RequestUri!.AbsoluteUri;
            if (unreachable)
                throw new HttpRequestException("no route to " + LastUrl);

            var response = new HttpResponseMessage(status);
            if (status == HttpStatusCode.OK)
                response.Content = new ByteArrayContent(Tile());
            return response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(Send(request, cancellationToken));

        internal static byte[] Tile()
        {
            var pixels = new byte[256 * 256 * 3];
            Array.Fill(pixels, (byte)0x9A);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(
                BitmapSource.Create(256, 256, 96, 96, PixelFormats.Rgb24, null, pixels, 256 * 3)));
            using var stream = new MemoryStream();
            encoder.Save(stream);
            return stream.ToArray();
        }
    }

    private static void With(FakeTiles fake, Action test)
    {
        // GMapControl's static constructor installs the WPF image decoder.
        RuntimeHelpers.RunClassConstructor(typeof(GMapControl).TypeHandle);
        var client = MapTilerProvider.Client;
        MapTilerProvider.Client = MapTilerProvider.CreateClient(fake);
        MapTilerProvider.ApiKey = "secret-key";
        try
        {
            test();
        }
        finally
        {
            MapTilerProvider.Client = client;
            MapTilerProvider.ApiKey = string.Empty;
        }
    }

    [Fact]
    public void A_Tile_Comes_Back_With_The_Bytes_The_Cache_Stores()
    {
        var fake = new FakeTiles(HttpStatusCode.OK);
        With(fake, () =>
        {
            var image = MapTilerProvider.Satellite.GetTileImage(new GPoint(1, 2), 10);

            Assert.NotNull(image);
            Assert.NotEmpty(image!.Data.GetBuffer());
            Assert.Contains("/satellite-v4/256/10/1/2.jpg?key=secret-key", fake.LastUrl);
        });
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden, false, 403)]
    [InlineData(HttpStatusCode.NotFound, false, 404)]
    [InlineData(HttpStatusCode.OK, true, 0)]
    public void A_Failed_Tile_Never_Names_The_Key(HttpStatusCode status, bool unreachable, int reported)
    {
        With(new FakeTiles(status, unreachable), () =>
        {
            var answered = 0;
            void Record(string key, int code) => answered = code;
            MapTilerProvider.TileAnswered += Record;
            try
            {
                var error = Assert.Throws<IOException>(
                    () => MapTilerProvider.Street.GetTileImage(new GPoint(0, 0), 1));

                Assert.DoesNotContain("secret-key", error.ToString());
                Assert.Equal(reported, answered);
            }
            finally
            {
                MapTilerProvider.TileAnswered -= Record;
            }
        });
    }

    [Fact]
    public void Without_A_Key_The_Map_Stays_On_Google()
    {
        // The offline layer is the operator's file whether or not there is a key.
        MapLayer[] online = Enum.GetValues<MapLayer>().Where(layer => layer != MapLayer.Offline).ToArray();
        foreach (var layer in online)
        {
            Assert.IsNotType<MapTilerProvider>(GMapHost.ProviderFor(layer, mapTiler: false));
            var provider = Assert.IsType<MapTilerProvider>(GMapHost.ProviderFor(layer, mapTiler: true));
            Assert.True(provider.MaxZoom is null or >= 18, $"{provider.Name} stops at zoom {provider.MaxZoom}.");
        }

        Assert.Equal(3, online.Select(l => GMapHost.ProviderFor(l, true).DbId).Distinct().Count());
    }
}
