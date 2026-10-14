using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// Field separator selection. Colon is intentionally unsupported: timestamps such as
/// 15:00:10 contain colons, so ":" would shatter a valid frame.
/// </summary>
public class DelimiterTests
{
    [Theory]
    [InlineData(FieldDelimiter.Comma)]
    [InlineData(FieldDelimiter.Semicolon)]
    [InlineData(FieldDelimiter.Pipe)]
    public void Parses_The_Same_Frame_With_Each_Supported_Delimiter(FieldDelimiter delimiter)
    {
        char separator = (char)delimiter;
        var parser = new TelemetryParser(new ParserOptions { Delimiter = delimiter });

        var result = parser.Parse(TestData.WithDelimiter(TestData.InoLine8, separator));

        Assert.True(result.Success, result.Message);
        Assert.Equal(-7.2802d, result.Packet!.Container.Latitude);
        Assert.Equal(112.7831d, result.Packet.Container.Longitude);
        Assert.Equal(1.06d, result.Packet.Container.Voltage);
        Assert.Equal("15:00:10", result.Packet.Container.MissionTime); // colons survive
        Assert.Equal("SP1", result.Packet.Payloads[0].PacketType);
        Assert.Equal(35d, result.Packet.Payloads[1].RotationRate);
    }

    [Theory]
    [InlineData(FieldDelimiter.Semicolon)]
    [InlineData(FieldDelimiter.Pipe)]
    public void A_Frame_Using_The_Wrong_Delimiter_Is_Dropped_Not_Corrupted(FieldDelimiter delimiter)
    {
        // Default options still expect commas.
        var result = new TelemetryParser().Parse(TestData.WithDelimiter(TestData.InoLine8, (char)delimiter));

        Assert.False(result.Success);
        Assert.Equal(ParseError.FieldCountMismatch, result.Error);
        Assert.Single(result.Fields!);
    }

    [Fact]
    public void Delimiter_Colon_Would_Split_Timestamps_And_Is_Not_Offered()
    {
        // Guards the enum contract: FieldDelimiter must not grow a colon member without
        // also changing how timestamps are tokenized.
        Assert.Equal(new[] { FieldDelimiter.Comma, FieldDelimiter.Semicolon, FieldDelimiter.Pipe },
            Enum.GetValues<FieldDelimiter>());

        string colonLine = TestData.WithDelimiter(TestData.InoLine8, ':');
        var result = new TelemetryParser().Parse(colonLine);

        Assert.False(result.Success);
        Assert.Equal(ParseError.FieldCountMismatch, result.Error);
    }
}
