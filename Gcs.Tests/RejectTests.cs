using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// Damaged frames must be dropped (never partially applied) and counted up.
/// </summary>
public class RejectTests
{
    [Fact]
    public void Empty_And_Whitespace_Input_Is_Rejected()
    {
        var parser = new TelemetryParser();

        Assert.Equal(ParseError.Empty, parser.Parse(null).Error);
        Assert.Equal(ParseError.Empty, parser.Parse(string.Empty).Error);
        Assert.Equal(ParseError.Empty, parser.Parse("   ").Error);
        Assert.Equal(ParseError.Empty, parser.Parse("\n\r").Error);
    }

    [Theory]
    [InlineData("2722,15:00:10", ParseError.FieldCountMismatch)]                 // truncated
    [InlineData(TestData.InoLine8 + ",99", ParseError.FieldCountMismatch)]       // over-long
    [InlineData("2722,15:00:10,0100,C,F,N,N,abc,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6,SP2Release,0045,0020,SP2XON,2722,15:00:10,0045,SP1,435,29.7,37,2722,15:00:10,0020,SP2,400,30,35", ParseError.NumericError)]
    public void Damaged_Frames_Are_Dropped(string line, ParseError expected)
    {
        var result = new TelemetryParser().Parse(line);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Error);
        Assert.Null(result.Packet);
    }

    [Theory]
    [InlineData("2722\u0007,15:00:10")]                       // control character
    [InlineData("2722,15:00:10,0100")]                        // partial
    public void Frames_With_NonPrintable_Or_Unusable_Content_Are_Rejected_Before_Splitting(string line)
    {
        var result = new TelemetryParser().Parse(line);

        Assert.False(result.Success);
    }

    [Fact]
    public void A_Leading_Space_Is_Rejected_Matching_The_Legacy_Printable_Ascii_Gate()
    {
        // Base Form1.cs uses [^!-~]; space (0x20) is outside that range.
        var result = new TelemetryParser().Parse(" " + TestData.InoLine8);

        Assert.False(result.Success);
        Assert.Equal(ParseError.NonPrintable, result.Error);
    }

    [Fact]
    public void Rejects_When_The_TeamId_Does_Not_Match_The_Configured_One()
    {
        var parser = new TelemetryParser(new ParserOptions { ExpectedTeamId = 2722 });

        Assert.True(parser.Parse(TestData.InoLine8).Success);

        var mismatch = parser.Parse(TestData.WithField(TestData.InoLine8, 0, "1234"));

        Assert.False(mismatch.Success);
        Assert.Equal(ParseError.TeamIdMismatch, mismatch.Error);
    }

    [Fact]
    public void Counters_Tally_Received_Accepted_And_Rejected_By_Reason()
    {
        var parser = new TelemetryParser();

        parser.Parse(TestData.InoLine8);                       // ok
        parser.Parse(TestData.InoLine10);                      // ok
        parser.Parse("2722,15:00:10");                         // field count
        parser.Parse("2722,15:00:10");                         // field count
        parser.Parse(TestData.InoLine8 + "~");                 // half envelope
        parser.Parse(string.Empty);                            // empty

        Assert.Equal(6, parser.ReceivedCount);
        Assert.Equal(2, parser.AcceptedCount);
        Assert.Equal(4, parser.RejectedCount);
        Assert.Equal(2, parser.RejectedByError[ParseError.FieldCountMismatch]);
        Assert.Equal(1, parser.RejectedByError[ParseError.EnvelopeMissing]);
        Assert.Equal(1, parser.RejectedByError[ParseError.Empty]);
        Assert.False(parser.RejectedByError.ContainsKey(ParseError.None));
    }

    [Fact]
    public void A_Failed_Parse_Leaves_No_Packet_Behind_To_Display()
    {
        var parser = new TelemetryParser();

        Assert.NotNull(parser.Parse(TestData.InoLine8).Packet);
        Assert.Null(parser.Parse("garbage").Packet);
    }
}
