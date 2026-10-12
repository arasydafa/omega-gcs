using Gcs.Core.Parsing;
using Xunit;

namespace Gcs.Tests;

/// <summary>
/// The schema layer: any wire format can be bound to the canonical model by declaring
/// field positions (and unit scaling), while the legacy layout stays the parity anchor.
/// </summary>
public class TelemetrySchemaTests
{
    /// <summary>
    /// A deliberately alien wire format: semicolon delimited, no envelope, no team id,
    /// altitude in centimetres, 8 fields, no payload blocks at all.
    /// </summary>
    private static readonly TelemetrySchema AlienSchema = new()
    {
        Container =
        [
            new SchemaField { Name = "missionTime", Index = 0 },
            new SchemaField { Name = "packetCount", Index = 1 },
            new SchemaField { Name = "altitude", Index = 2, Scale = 0.01 },
            new SchemaField { Name = "temperature", Index = 3 },
            new SchemaField { Name = "voltage", Index = 4 },
            new SchemaField { Name = "latitude", Index = 5 },
            new SchemaField { Name = "longitude", Index = 6 },
            new SchemaField { Name = "softwareState", Index = 7 },
        ],
        Payloads = [],
    };

    private const string AlienLine = "15:00:10;0100;3800;29.5;1.06;-7.2802;112.7831;ASCENT";

    private static TelemetryParser AlienParser(int? expectedTeamId = null) => new(
        new ParserOptions
        {
            Header = string.Empty,
            Footer = string.Empty,
            Delimiter = FieldDelimiter.Semicolon,
            RequireFieldCount = 0,
            ExpectedTeamId = expectedTeamId,
        },
        AlienSchema);

    [Fact]
    public void A_Foreign_Wire_Format_Parses_Into_The_Same_Canonical_Model()
    {
        var result = AlienParser().Parse(AlienLine);

        Assert.True(result.Success, result.Message);
        var c = result.Packet!.Container;

        Assert.Equal("15:00:10", c.MissionTime);
        Assert.Equal(100, c.PacketCount);
        Assert.Equal(38.0, c.Altitude, 6);      // 3800 cm scaled by 0.01
        Assert.Equal(29.5, c.Temperature);
        Assert.Equal(1.06, c.Voltage);
        Assert.Equal(-7.2802, c.Latitude);
        Assert.Equal(112.7831, c.Longitude);
        Assert.Equal("ASCENT", c.SoftwareState);
    }

    [Fact]
    public void Fields_The_Wire_Does_Not_Carry_Fall_Back_To_Defaults()
    {
        var result = AlienParser().Parse(AlienLine);

        Assert.True(result.Success, result.Message);
        var packet = result.Packet!;

        Assert.Equal(0, packet.Container.TeamId);           // no team field on this wire
        Assert.Equal(string.Empty, packet.Container.CmdEcho); // no cmd echo field
        Assert.Equal(0, packet.Sp1.TeamId);                 // no payload blocks at all
        Assert.Equal(0, packet.Sp2.PacketCount);
    }

    [Fact]
    public void Team_Enforcement_Is_Skipped_When_The_Schema_Has_No_Team_Field()
    {
        // The station still expects team 2722, but this wire format has no team id:
        // a mission-agnostic frame must pass instead of being rejected.
        var result = AlienParser(expectedTeamId: 2722).Parse(AlienLine);

        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void Frames_Shorter_Than_The_Schema_Are_Rejected()
    {
        var result = AlienParser().Parse("15:00:10;0100;3800");

        Assert.False(result.Success);
        Assert.Equal(ParseError.FieldCountMismatch, result.Error);
    }

    [Fact]
    public void A_Bad_Number_Reports_The_Position_From_The_Schema()
    {
        var result = AlienParser().Parse("15:00:10;0100;not-a-number;29.5;1.06;-7.2802;112.7831;ASCENT");

        Assert.False(result.Success);
        Assert.Equal(ParseError.NumericError, result.Error);
        Assert.Equal("Field 2 ('not-a-number') is not a valid number.", result.Message);
    }

    [Fact]
    public void Rotation_Rate_Is_Stored_As_An_Absolute_Value_On_Any_Schema()
    {
        var schema = new TelemetrySchema
        {
            Container = [new SchemaField { Name = "altitude", Index = 0 }],
            Payloads =
            [
                new PayloadSchema
                {
                    Name = "sp1",
                    Fields = [new SchemaField { Name = "rotationRate", Index = 1 }],
                },
            ],
        };
        var parser = new TelemetryParser(
            new ParserOptions
            {
                Header = string.Empty,
                Footer = string.Empty,
                Delimiter = FieldDelimiter.Semicolon,
                RequireFieldCount = 0,
            },
            schema);

        var result = parser.Parse("10;-37.5");

        Assert.True(result.Success, result.Message);
        Assert.Equal(37.5, result.Packet!.Sp1.RotationRate);
    }

    [Fact]
    public void The_Legacy_Schema_Layout_Matches_The_Reference_Firmware_Frame()
    {
        var legacy = TelemetrySchema.Legacy;

        Assert.Equal(19, legacy.Container.Count);              // 19 container fields
        Assert.Equal(2, legacy.Payloads.Count);                // SP1 + SP2
        Assert.All(legacy.Payloads, block => Assert.Equal(7, block.Fields.Count));
        Assert.Equal(32, legacy.MaxIndex);                     // 33 fields total
        Assert.Equal(0, legacy.Container.Single(f => f.Name == "teamId").Index);
        Assert.Equal(11, legacy.Container.Single(f => f.Name == "latitude").Index);
        Assert.Equal(12, legacy.Container.Single(f => f.Name == "longitude").Index);
        Assert.Equal(19, legacy.Payloads[0].Fields.Single(f => f.Name == "teamId").Index);
        Assert.Equal(26, legacy.Payloads[1].Fields.Single(f => f.Name == "teamId").Index);
    }

    [Fact]
    public void The_Explicit_Legacy_Schema_Agrees_With_The_Default_Parser()
    {
        var options = new ParserOptions { ExpectedTeamId = 2722 };
        var byDefault = new TelemetryParser(options);
        var explicitLegacy = new TelemetryParser(options, TelemetrySchema.Legacy);

        var a = byDefault.Parse(TestData.InoLine8);
        var b = explicitLegacy.Parse(TestData.InoLine8);

        Assert.True(a.Success, a.Message);
        Assert.True(b.Success, b.Message);
        Assert.Equal(a.Packet!.Container, b.Packet!.Container);
        Assert.Equal(a.Packet!.Sp1, b.Packet!.Sp1);
        Assert.Equal(a.Packet!.Sp2, b.Packet!.Sp2);

        // And the reference frame still lands on its canonical values.
        Assert.Equal(2722, b.Packet!.Container.TeamId);
        Assert.Equal(380.0, b.Packet!.Container.Altitude);
        Assert.Equal(-7.2802, b.Packet!.Container.Latitude);
        Assert.Equal(112.7831, b.Packet!.Container.Longitude);
        Assert.Equal(435.0, b.Packet!.Sp1.Altitude);
        Assert.Equal(37.0, b.Packet!.Sp1.RotationRate);
    }

    [Theory]
    [InlineData("teamId", FieldKind.Int)]
    [InlineData("packetCount", FieldKind.Int)]
    [InlineData("gpsSatellites", FieldKind.Int)]
    [InlineData("altitude", FieldKind.Double)]
    [InlineData("latitude", FieldKind.Double)]
    [InlineData("rotationRate", FieldKind.Double)]
    [InlineData("missionTime", FieldKind.Text)]
    [InlineData("softwareState", FieldKind.Text)]
    [InlineData("cmdEcho", FieldKind.Text)]
    [InlineData("someFutureField", FieldKind.Text)]
    public void Field_Kinds_Are_Classified_By_Canonical_Name(string name, FieldKind expected)
        => Assert.Equal(expected, TelemetrySchema.KindOf(name));

    [Fact]
    public void Canonical_Field_Names_Are_Whitelisted()
    {
        Assert.True(TelemetrySchema.IsKnownContainerField("cmdEcho"));
        Assert.False(TelemetrySchema.IsKnownContainerField("rotationRate"));
        Assert.True(TelemetrySchema.IsKnownPayloadField("rotationRate"));
        Assert.False(TelemetrySchema.IsKnownPayloadField("cmdEcho"));
    }
}
