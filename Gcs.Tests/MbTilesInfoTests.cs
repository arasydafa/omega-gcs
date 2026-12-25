using Gcs.Core.Navigation;

namespace Gcs.Tests;

public sealed class MbTilesInfoTests
{
    [Fact]
    public void Rows_Are_Counted_From_The_South()
    {
        Assert.Equal(0, MbTilesInfo.FlipRow(0, 0));
        Assert.Equal(1023, MbTilesInfo.FlipRow(0, 10));
        Assert.Equal(622, MbTilesInfo.FlipRow(401, 10));
    }

    [Fact]
    public void Reads_Zooms_And_Plain_Text_Attribution_And_Refuses_Vector_Tiles()
    {
        var info = MbTilesInfo.From(
            new Dictionary<string, string> { ["format"] = "png", ["attribution"] = "<a href=\"x\">&copy; Survey</a>" },
            (3, 14));
        Assert.Equal((3, 14, "\u00A9 Survey"), (info.MinZoom, info.MaxZoom, info.Attribution));

        Assert.Throws<InvalidDataException>(() => MbTilesInfo.From(
            new Dictionary<string, string> { ["format"] = "pbf" }, (0, 1)));
    }
}
