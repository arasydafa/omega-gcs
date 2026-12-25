using Gcs.Core.Health;

namespace Gcs.Tests;

public sealed class SilentLinkMonitorTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-06T10:00:00Z");
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public void A_Fresh_Link_Is_Not_Restarted()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);

        Assert.False(monitor.ShouldRestart(T0.AddSeconds(14), Timeout));
    }

    [Fact]
    public void A_Silent_Link_Is_Restarted_At_The_Timeout()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);
        monitor.Progress(T0);

        Assert.True(monitor.ShouldRestart(T0.AddSeconds(15), Timeout));
    }

    [Fact]
    public void A_Link_That_Never_Delivered_A_Frame_Is_Left_Alone()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);

        Assert.False(monitor.ShouldRestart(T0.AddHours(1), Timeout));
    }

    [Fact]
    public void An_Automatic_Reopen_Remembers_The_Vehicle_Was_Heard()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);
        monitor.Progress(T0);
        monitor.LinkClosed();
        monitor.LinkOpened(T0.AddSeconds(30));

        Assert.True(monitor.ShouldRestart(T0.AddSeconds(45), Timeout));

        monitor.Forget();
        Assert.False(monitor.ShouldRestart(T0.AddHours(1), Timeout));
    }

    [Fact]
    public void An_Accepted_Frame_Resets_The_Timer()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);
        monitor.Progress(T0.AddSeconds(10));

        Assert.False(monitor.ShouldRestart(T0.AddSeconds(20), Timeout));
        Assert.True(monitor.ShouldRestart(T0.AddSeconds(25), Timeout));
    }

    [Fact]
    public void A_Closed_Link_Is_Not_Restarted()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);
        monitor.LinkClosed();

        Assert.False(monitor.ShouldRestart(T0.AddHours(1), Timeout));
    }

    [Fact]
    public void Zero_Timeout_Disables_The_Watchdog()
    {
        var monitor = new SilentLinkMonitor();
        monitor.LinkOpened(T0);

        Assert.False(monitor.ShouldRestart(T0.AddHours(1), TimeSpan.Zero));
    }
}
