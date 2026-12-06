using Gcs.Transport.Serial;

namespace Gcs.Tests;

public sealed class SerialLineFramerTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-06T10:00:00Z");

    [Fact]
    public void It_Splits_Multiple_Frames_And_Keeps_The_Remainder()
    {
        var framer = new SerialLineFramer("\n\r", clock: () => T0);

        IReadOnlyList<string> lines = framer.Feed("a\n\rb\n\rc");

        Assert.Equal(new[] { "a", "b" }, lines);
        Assert.Equal(1, framer.BufferedChars);

        Assert.Equal(new[] { "c" }, framer.Feed("\n\r"));
        Assert.Equal(0, framer.BufferedChars);
    }

    [Fact]
    public void A_Terminator_Split_Across_Chunks_Still_Completes_The_Frame()
    {
        var framer = new SerialLineFramer("\n\r", clock: () => T0);

        Assert.Empty(framer.Feed("frame\n"));
        Assert.Equal(new[] { "frame" }, framer.Feed("\r"));
    }

    [Fact]
    public void A_Stale_Partial_Frame_Is_Dropped_On_The_Next_Chunk()
    {
        DateTimeOffset now = T0;
        var framer = new SerialLineFramer(
            "\n\r",
            staleAfter: TimeSpan.FromSeconds(5),
            clock: () => now);

        Assert.Empty(framer.Feed("garbage"));

        now = T0.AddSeconds(6);
        IReadOnlyList<string> lines = framer.Feed("clean\n\r");

        Assert.Equal(new[] { "clean" }, lines);
        Assert.Equal(1, framer.PartialDrops);
    }

    [Fact]
    public void An_Oversized_Partial_Frame_Is_Dropped_And_The_Next_Frame_Resynchronises()
    {
        var framer = new SerialLineFramer("\n", maxBufferedChars: 16, clock: () => T0);

        Assert.Empty(framer.Feed(new string('x', 32)));
        Assert.Equal(1, framer.PartialDrops);
        Assert.Equal(new[] { "ok" }, framer.Feed("ok\n"));
    }

    [Fact]
    public void Reset_Drops_The_Pending_Partial_Frame()
    {
        var framer = new SerialLineFramer("\n", clock: () => T0);
        framer.Feed("partial");

        framer.Reset();

        Assert.Equal(0, framer.BufferedChars);
        Assert.Equal(new[] { "next" }, framer.Feed("next\n"));
    }

    [Fact]
    public void A_Command_Terminator_Is_Appended_Exactly_Once()
    {
        Assert.Equal("x\n", SerialTelemetrySource.AppendCommandTerminator("x", "\n"));
        Assert.Equal("x\n", SerialTelemetrySource.AppendCommandTerminator("x\n", "\n"));
        Assert.Equal("x", SerialTelemetrySource.AppendCommandTerminator("x", string.Empty));
        Assert.Equal("x", SerialTelemetrySource.AppendCommandTerminator("x", null));
    }
}
