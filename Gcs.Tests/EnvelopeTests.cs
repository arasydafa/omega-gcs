using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// Header / footer handling. The default preset is '#' / '~', but the reference firmware
/// emits a bare line, so the default mode is lenient: strip the envelope when it is there,
/// accept a bare line, reject a half-envelope.
/// </summary>
public class EnvelopeTests
{
    [Fact]
    public void Lenient_Accepts_A_Bare_Line_Without_Envelope()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Lenient_Strips_The_Default_Sharp_Tilde_Envelope()
    {
        string enveloped = TestData.WithEnvelope(TestData.InoLine8, "#", "~");

        var result = new TelemetryParser().Parse(enveloped);

        Assert.True(result.Success, result.Message);
        Assert.Equal(-7.2802d, result.Packet!.Container.Latitude);
        Assert.Equal(33, result.Packet.RawFields.Count);
        Assert.Equal("2722", result.Packet.RawFields[0]);
        Assert.Equal("35", result.Packet.RawFields[32]);

        // RawLine keeps what was received (for the serial monitor), the envelope is
        // only removed from the fields that get parsed.
        Assert.Equal(enveloped, result.RawLine);
        Assert.Equal(enveloped, result.Packet.RawLine);
        Assert.DoesNotContain('#', result.Packet.RawFields[0]);
        Assert.DoesNotContain('~', result.Packet.RawFields[32]);
    }

    [Theory]
    [InlineData("", "")]           // no envelope configured at all
    [InlineData("<GCS>", "</GCS>")] // multi-character envelope
    [InlineData("[", "]")]          // single-character, non-default pair
    public void Lenient_Accepts_Matching_Header_Footer_Pairs(string header, string footer)
    {
        var parser = new TelemetryParser(new ParserOptions { Header = header, Footer = footer });

        var result = parser.Parse(TestData.WithEnvelope(TestData.InoLine8, header, footer));

        Assert.True(result.Success, result.Message);
        Assert.Equal(33, result.Packet!.RawFields.Count);
        Assert.Equal(2722, result.Packet.Container.TeamId);
        Assert.Equal(112.7831d, result.Packet.Container.Longitude);
    }

    [Fact]
    public void Lenient_Rejects_A_Header_Without_A_Footer()
    {
        var result = new TelemetryParser().Parse("#" + TestData.InoLine8);

        Assert.False(result.Success);
        Assert.Equal(ParseError.EnvelopeMissing, result.Error);
    }

    [Fact]
    public void Lenient_Rejects_A_Footer_Without_A_Header()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8 + "~");

        Assert.False(result.Success);
        Assert.Equal(ParseError.EnvelopeMissing, result.Error);
    }

    [Fact]
    public void Strict_Rejects_A_Bare_Line()
    {
        var parser = new TelemetryParser(new ParserOptions { StrictEnvelope = true });

        var result = parser.Parse(TestData.InoLine8);

        Assert.False(result.Success);
        Assert.Equal(ParseError.EnvelopeMissing, result.Error);
    }

    [Fact]
    public void Strict_Accepts_A_Fully_Enveloped_Line()
    {
        var parser = new TelemetryParser(new ParserOptions { StrictEnvelope = true });

        var result = parser.Parse("#" + TestData.InoLine8 + "~");

        Assert.True(result.Success, result.Message);
        Assert.Equal(435d, result.Packet!.Payloads[0].Altitude);
    }

    [Fact]
    public void An_Envelope_That_Swallows_The_Whole_Frame_Is_Empty_Not_Valid()
    {
        var result = new TelemetryParser().Parse("#~");

        Assert.False(result.Success);
        Assert.Equal(ParseError.Empty, result.Error);
    }
}
