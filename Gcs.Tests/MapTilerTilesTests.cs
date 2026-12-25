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

    private sealed class Marking : ISecretProtector
    {
        public string Protect(string plaintext) => plaintext.Length == 0 ? "" : "locked:" + new string(plaintext.Reverse().ToArray());

        public string Unprotect(string stored)
            => stored.StartsWith("locked:", StringComparison.Ordinal) ? new string(stored[7..].Reverse().ToArray()) : stored;
    }

    [Fact]
    public void The_Key_Is_Never_Written_In_The_Clear()
    {
        var path = Path.Combine(Path.GetTempPath(), "omega-maptiler-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new AppSettingsStore(new Marking(), path);
            Assert.True(store.Save(new AppSettings { MapTilerKey = "secret-key" }));

            Assert.DoesNotContain("secret-key", File.ReadAllText(path));
            Assert.Equal("secret-key", store.Load().MapTilerKey);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void The_Key_Is_Trimmed()
        => Assert.Equal("abc", new AppSettings { MapTilerKey = "  abc " }.Normalized().MapTilerKey);
}
