using Gcs.Core.Navigation;

namespace Gcs.Tests;

public sealed class FirstFixTests
{
    [Fact]
    public void Keeps_The_First_Real_Position_From_The_Link()
    {
        var first = new FirstFix();
        first.Offer(0, 0, fromLink: true);
        first.Offer(1, 2, fromLink: false);
        Assert.Null(first.Position);

        first.Offer(37.2, -80.4, fromLink: true);
        first.Offer(38.0, -81.0, fromLink: true);
        Assert.Equal((37.2, -80.4), first.Position);
    }
}
