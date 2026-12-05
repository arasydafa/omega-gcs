using Gcs.Core.Navigation;
using Gcs.Logging;

namespace Gcs.Tests;

public sealed class RouteStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }
    }

    [Fact]
    public void Save_And_Load_Round_Trip()
    {
        string path = Path.Combine(_dir, "route.json");
        var route = new[]
        {
            new RouteWaypoint("Start", -6.2, 106.8, 100),
            new RouteWaypoint("Turn", -6.21, 106.81, 120),
        };

        Assert.True(RouteStore.Save(path, route, out string? error), error);
        IReadOnlyList<RouteWaypoint> loaded = RouteStore.Load(path);

        Assert.Equal(2, loaded.Count);
        Assert.Equal("Start", loaded[0].Name);
        Assert.Equal(-6.21, loaded[1].Latitude);
        Assert.Equal(120, loaded[1].Altitude);
    }

    [Fact]
    public void Invalid_And_Missing_Data_Is_Ignored()
    {
        string path = Path.Combine(_dir, "route.json");
        var route = new[]
        {
            new RouteWaypoint("Valid", -6.2, 106.8, 0),
            new RouteWaypoint("Bad", 100, 200, 0),
        };

        Assert.True(RouteStore.Save(path, route, out _));
        Assert.Single(RouteStore.Load(path));
        Assert.Empty(RouteStore.Load(Path.Combine(_dir, "missing.json")));
    }
}
