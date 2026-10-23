using Gcs.Core.Health;
using Gcs.Core.Models;

namespace Gcs.Tests;

/// <summary>
/// Telemetry freshness: the dashboard must be able to tell live frames from a frozen
/// display. These tests pin the Live/Stale/Lost boundaries, the reject streak that
/// clears on the next accepted frame, and the rule that a link fault wins over a
/// recent frame.
/// </summary>
public class TelemetryHealthTests
{
    private static TelemetryHealthTracker Tracker()
        => new(TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(10));

    private static readonly DateTime T0 = new(2026, 10, 20, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void No_Frame_Is_NoData()
    {
        var snapshot = Tracker().Snapshot(T0);

        Assert.Equal(TelemetryHealthState.NoData, snapshot.State);
        Assert.Null(snapshot.Age);
        Assert.Equal(0, snapshot.AcceptedFrames);
        Assert.False(snapshot.LinkFaulted);
    }

    [Fact]
    public void Accepted_Frame_Is_Live_With_An_Age()
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0);

        var snapshot = tracker.Snapshot(T0.AddSeconds(1.2));

        Assert.Equal(TelemetryHealthState.Live, snapshot.State);
        Assert.Equal(1.2, snapshot.Age!.Value.TotalSeconds, 6);
        Assert.Equal(1, snapshot.AcceptedFrames);
    }

    [Theory]
    [InlineData(3.0, TelemetryHealthState.Live)]
    [InlineData(3.1, TelemetryHealthState.Stale)]
    [InlineData(10.0, TelemetryHealthState.Stale)]
    [InlineData(10.1, TelemetryHealthState.Lost)]
    public void Silence_Crosses_Stale_Then_Lost(double seconds, TelemetryHealthState expected)
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0);

        Assert.Equal(expected, tracker.Snapshot(T0.AddSeconds(seconds)).State);
    }

    [Fact]
    public void Rejects_Count_And_Clear_On_The_Next_Accepted_Frame()
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0);
        tracker.FrameRejected("field count 19, expected 18");
        tracker.FrameRejected("field count 19, expected 18");

        var rejected = tracker.Snapshot(T0.AddSeconds(2));

        Assert.Equal(2, rejected.RejectedFrames);
        Assert.Equal(2, rejected.RejectsSinceAccept);
        Assert.Equal("field count 19, expected 18", rejected.LastRejectReason);

        tracker.FrameAccepted(T0.AddSeconds(3));
        var accepted = tracker.Snapshot(T0.AddSeconds(3));

        Assert.Equal(2, accepted.AcceptedFrames);
        Assert.Equal(0, accepted.RejectsSinceAccept);
        Assert.Equal(2, accepted.RejectedFrames);
    }

    [Fact]
    public void Replay_Frames_Do_Not_Count_As_Live_Telemetry()
    {
        var tracker = Tracker();

        // A local replay can move the map while the link is closed; it is historical
        // display data, not evidence that the telemetry link is up.
        tracker.FrameAccepted(T0, TelemetryOrigin.Replay);

        var snapshot = tracker.Snapshot(T0.AddSeconds(1));

        Assert.Equal(TelemetryHealthState.NoData, snapshot.State);
        Assert.Null(snapshot.Age);
        Assert.Equal(0, snapshot.AcceptedFrames);
    }

    [Fact]
    public void Replay_Frames_Do_Not_Clear_A_Link_Fault()
    {
        var tracker = Tracker();
        tracker.LinkFaulted("The port was closed.");

        tracker.FrameAccepted(T0, TelemetryOrigin.Replay);

        var snapshot = tracker.Snapshot(T0.AddSeconds(1));

        Assert.Equal(TelemetryHealthState.Lost, snapshot.State);
        Assert.True(snapshot.LinkFaulted);
        Assert.Equal("The port was closed.", snapshot.LinkFaultMessage);
        Assert.Equal(0, snapshot.AcceptedFrames);
    }

    [Fact]
    public void Link_Frames_Still_Update_Health_After_A_Replay_Frame()
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0, TelemetryOrigin.Replay);
        tracker.FrameAccepted(T0.AddSeconds(1), TelemetryOrigin.Link);

        var snapshot = tracker.Snapshot(T0.AddSeconds(1));

        Assert.Equal(TelemetryHealthState.Live, snapshot.State);
        Assert.Equal(1, snapshot.AcceptedFrames);
    }

    [Fact]
    public void A_Reject_Without_A_Reason_Gets_A_Readable_Fallback()
    {
        var tracker = Tracker();
        tracker.FrameRejected("   ");

        Assert.Equal("unparseable frame", tracker.Snapshot(T0).LastRejectReason);
    }

    [Fact]
    public void Link_Fault_Wins_Over_A_Recent_Frame()
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0);
        tracker.LinkFaulted("The port was closed.");

        var snapshot = tracker.Snapshot(T0.AddSeconds(1));

        Assert.Equal(TelemetryHealthState.Lost, snapshot.State);
        Assert.True(snapshot.LinkFaulted);
        Assert.Equal("The port was closed.", snapshot.LinkFaultMessage);
    }

    [Fact]
    public void Accepting_A_Frame_After_A_Fault_Clears_The_Fault()
    {
        var tracker = Tracker();
        tracker.LinkFaulted("The port was closed.");
        tracker.FrameAccepted(T0.AddSeconds(1));

        var snapshot = tracker.Snapshot(T0.AddSeconds(1));

        Assert.Equal(TelemetryHealthState.Live, snapshot.State);
        Assert.False(snapshot.LinkFaulted);
        Assert.Null(snapshot.LinkFaultMessage);
    }

    [Fact]
    public void A_Clock_That_Moves_Backwards_Clamps_The_Age_To_Zero()
    {
        var tracker = Tracker();
        tracker.FrameAccepted(T0);

        var snapshot = tracker.Snapshot(T0.AddSeconds(-2));

        Assert.Equal(TimeSpan.Zero, snapshot.Age);
        Assert.Equal(TelemetryHealthState.Live, snapshot.State);
    }

    [Fact]
    public void The_Lost_Window_Cannot_Be_Shorter_Than_Stale()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new TelemetryHealthTracker(TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(3)));
    }
}
