using Gcs.Core.Health;

namespace Gcs.Tests;

public sealed class PacketSequenceTrackerTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-06T10:00:00Z");

    [Fact]
    public void The_First_Packet_And_A_Continuous_Stream_Have_No_Gap()
    {
        var tracker = new PacketSequenceTracker();

        Assert.Equal(0, tracker.Observe(10, T0).MissingFrames);
        Assert.Equal(0, tracker.Observe(11, T0.AddSeconds(1)).MissingFrames);
        Assert.Equal(0, tracker.Observe(12, T0.AddSeconds(2)).MissingFrames);

        PacketSequenceSnapshot snapshot = tracker.Snapshot;
        Assert.Equal(0, snapshot.TotalMissingFrames);
        Assert.Equal(0, snapshot.Gaps);
        Assert.Equal(12, snapshot.LastPacketCount);
    }

    [Fact]
    public void A_Forward_Jump_Counts_Every_Missing_Frame()
    {
        var tracker = new PacketSequenceTracker();
        tracker.Observe(10, T0);

        PacketSequenceObservation observation = tracker.Observe(14, T0.AddSeconds(1));

        Assert.Equal(3, observation.MissingFrames);
        Assert.False(observation.IsReset);
        Assert.Equal(1, tracker.Snapshot.Gaps);
        Assert.Equal(3, tracker.Snapshot.TotalMissingFrames);
        Assert.Equal(3, tracker.Snapshot.LastGapMissingFrames);
        Assert.Equal(T0.AddSeconds(1), tracker.Snapshot.LastGapAt);
    }

    [Fact]
    public void A_Backward_Jump_Is_A_Counter_Reset_Not_Loss()
    {
        var tracker = new PacketSequenceTracker();
        tracker.Observe(100, T0);

        PacketSequenceObservation observation = tracker.Observe(1, T0.AddSeconds(1));

        Assert.True(observation.IsReset);
        Assert.Equal(0, observation.MissingFrames);
        Assert.Equal(1, tracker.Snapshot.Resets);
        Assert.Equal(0, tracker.Snapshot.TotalMissingFrames);
        Assert.Equal(T0.AddSeconds(1), tracker.Snapshot.LastResetAt);
    }

    [Fact]
    public void A_Repeated_Count_Is_A_Duplicate_Not_A_Gap()
    {
        var tracker = new PacketSequenceTracker();
        tracker.Observe(5, T0);

        PacketSequenceObservation observation = tracker.Observe(5, T0.AddSeconds(1));

        Assert.True(observation.IsDuplicate);
        Assert.Equal(0, observation.MissingFrames);
        Assert.Equal(1, tracker.Snapshot.Duplicates);
    }

    [Fact]
    public void Reset_Forgets_The_Old_Baseline()
    {
        var tracker = new PacketSequenceTracker();
        tracker.Observe(10, T0);
        tracker.Reset();

        Assert.Null(tracker.Snapshot.LastPacketCount);
        Assert.Equal(0, tracker.Snapshot.TotalMissingFrames);

        tracker.Observe(500, T0.AddSeconds(1));
        Assert.Equal(0, tracker.Snapshot.TotalMissingFrames);
    }

    [Fact]
    public void Negative_Counts_Are_Ignored()
    {
        var tracker = new PacketSequenceTracker();
        tracker.Observe(5, T0);

        PacketSequenceObservation observation = tracker.Observe(-1, T0.AddSeconds(1));

        Assert.False(observation.IsReset);
        Assert.Equal(0, observation.MissingFrames);
        Assert.Equal(5, tracker.Snapshot.LastPacketCount);
    }

    [Fact]
    public void Recent_Loss_Forgets_Frames_Older_Than_The_Window()
    {
        var tracker = new PacketSequenceTracker();
        var start = DateTimeOffset.Parse("2026-10-28T12:00:00Z");
        tracker.Observe(1, start);
        tracker.Observe(5, start.AddSeconds(1));
        tracker.Observe(6, start.AddSeconds(90));
        tracker.Observe(8, start.AddSeconds(91));

        Assert.Equal((2, 1), tracker.Recent(start.AddSeconds(92), TimeSpan.FromSeconds(60)));
        Assert.Equal((4, 4), tracker.Recent(start.AddSeconds(92), TimeSpan.FromSeconds(120)));

        tracker.Reset();
        Assert.Equal((0, 0), tracker.Recent(start.AddSeconds(92), TimeSpan.FromSeconds(120)));
    }
}
