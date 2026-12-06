using Gcs.Core.Geo;
using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// Protocol-agnostic integrity gates: finite numbers, WGS-84 coordinate ranges and a
/// usable map position. These protect the map and the logs even when a mission has no
/// checksum on the wire.
/// </summary>
public sealed class FrameIntegrityTests
{
    [Fact]
    public void A_Latitude_Outside_The_Wgs84_Range_Is_Rejected()
    {
        TelemetryParser parser = CoordinateParser();

        ParseResult result = parser.Parse("-90.01,106.8");

        Assert.False(result.Success);
        Assert.Equal(ParseError.FieldOutOfRange, result.Error);
    }

    [Fact]
    public void A_Longitude_Outside_The_Wgs84_Range_Is_Rejected()
    {
        TelemetryParser parser = CoordinateParser();

        Assert.Equal(ParseError.FieldOutOfRange, parser.Parse("0,180.01").Error);
    }

    [Fact]
    public void A_Zero_Zero_Position_Is_Kept_As_The_No_Fix_Sentinel()
    {
        ParseResult result = CoordinateParser().Parse("0,0");

        Assert.True(result.Success, result.Message);
        Assert.False(GeoDistance.HasFix(0, 0));
    }

    [Theory]
    [InlineData("NaN,0")]
    [InlineData("0,Infinity")]
    [InlineData("-Infinity,0")]
    public void Non_Finite_Numbers_Are_Rejected(string line)
    {
        ParseResult result = CoordinateParser().Parse(line);

        Assert.False(result.Success);
        Assert.Equal(ParseError.NumericError, result.Error);
    }

    [Fact]
    public void A_Fix_Requires_Finite_In_Range_Non_Zero_Coordinates()
    {
        Assert.True(GeoDistance.HasFix(-7.2802, 112.7831));
        Assert.False(GeoDistance.HasFix(double.NaN, 112.7831));
        Assert.False(GeoDistance.HasFix(91, 112.7831));
        Assert.False(GeoDistance.HasFix(0, 181));
    }

    private static TelemetryParser CoordinateParser()
    {
        var options = new ParserOptions
        {
            Header = string.Empty,
            Footer = string.Empty,
            RequireFieldCount = 2,
        };

        var schema = new TelemetrySchema
        {
            Container =
            [
                new SchemaField { Name = "latitude", Index = 0 },
                new SchemaField { Name = "longitude", Index = 1 },
            ],
            Payloads = Array.Empty<PayloadSchema>(),
        };

        return new TelemetryParser(options, schema);
    }
}
