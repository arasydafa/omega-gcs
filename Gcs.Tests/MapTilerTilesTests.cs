using Gcs.Core.Navigation;
using Gcs.Transport.Settings;
using Xunit;

namespace Gcs.Tests;

public class MapTilerTilesTests
{
    [Theory]
    [InlineData(MapTilerStyle.Street, "streets-v4/256/10/1/2.png")]
    [InlineData(MapTilerStyle.Satellite, "satellite-v4/256/10/1/2.jpg")]
    [InlineData(MapTilerStyle.Terrain, "outdoor-v4/256/10/1/2.png")]
    public void Each_Style_Has_Its_Own_256px_Tile_Address(MapTilerStyle style, string tail)
    {
        var url = MapTilerTiles.Url(style, 1, 2, 10, " k&y ");

        Assert.Equal($"https://api.maptiler.com/maps/{tail}?key=k%26y", url);
    }

    [Fact]
    public void An_Empty_Key_Builds_No_Address()
        => Assert.Throws<ArgumentException>(() => MapTilerTiles.Url(MapTilerStyle.Street, 0, 0, 0, " "));

    [Fact]
    public void The_Key_Is_Trimmed()
        => Assert.Equal("abc", new AppSettings { MapTilerKey = "  abc " }.Normalized().MapTilerKey);
}
