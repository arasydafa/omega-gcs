using Gcs.Core.Parsing;
using Gcs.Core.Profile;

namespace Gcs.Tests;

/// <summary>
/// Profiles with several streams: each packet kind has its own layout, fields carry
/// roles, and a blank value stays absent instead of becoming zero.
/// </summary>
public class StreamProfileTests
{
    private const string Json = """
        {
          "version": 1,
          "name": "two sources",
          "wire": { "header": "", "footer": "", "delimiter": ",", "requireFieldCount": 0 },
          "streams": [
            {
              "name": "container", "matchIndex": 3, "matchSuffix": "C",
              "fields": [
                { "name": "TEAM", "index": 0, "role": "teamId" },
                { "name": "COUNT", "index": 1, "type": "Int", "role": "packetCount" },
                { "name": "ALT", "index": 2, "type": "double", "unit": "m", "role": "altitude" },
                { "name": "ID", "index": 3 },
                { "name": "LAT", "index": 4, "type": "double", "role": "latitude" }
              ]
            },
            {
              "name": "payload", "matchIndex": 3, "matchSuffix": "P",
              "fields": [
                { "name": "TEAM", "index": 0, "role": "teamId" },
                { "name": "COUNT", "index": 1, "type": "int", "role": "packetCount" },
                { "name": "ACCEL", "index": 2, "type": "double", "unit": "m/s2" },
                { "name": "ID", "index": 3 }
              ]
            }
          ]
        }
        """;

    private static TelemetryParser Parser(int? team = null)
    {
        var loader = new ProfileLoader();
        MissionProfile? profile = loader.FromJson(Json);
        Assert.True(profile is not null, loader.LastError);
        return new TelemetryParser(profile!.ToParserOptions(team), profile.ToTelemetrySchema());
    }

    [Fact]
    public void Each_Stream_Reads_Its_Own_Layout()
    {
        TelemetryParser parser = Parser(team: 1001);

        ParseResult container = parser.Parse("1001,7,120.5,1001C,37.5");
        ParseResult payload = parser.Parse("1001,3,9.81,1001P");

        Assert.True(container.Success, container.Message);
        Assert.True(container.Packet!.IsPrimary);
        Assert.Equal("container", container.Packet.Stream);
        Assert.Equal(120.5, container.Packet.Container.Altitude);
        Assert.Equal(7, container.Packet.Container.PacketCount);
        Assert.Equal(1001, container.Packet.Container.TeamId);

        Assert.True(payload.Success, payload.Message);
        Assert.False(payload.Packet!.IsPrimary);
        Assert.Equal("payload", payload.Packet.Stream);
        Assert.Equal(9.81, payload.Packet.Values.Single(v => v.Name == "ACCEL").Number);
        Assert.False(payload.Packet.Has(FieldRoles.Altitude));
    }

    [Fact]
    public void A_Blank_Value_Is_Absent_Not_Zero()
    {
        ParseResult result = Parser().Parse("1001,,,1001C,");

        Assert.True(result.Success, result.Message);
        Assert.False(result.Packet!.Has(FieldRoles.PacketCount));
        Assert.False(result.Packet.Has(FieldRoles.Altitude));
        Assert.False(result.Packet.Has(FieldRoles.Latitude));
        Assert.Null(result.Packet.Values.Single(v => v.Name == "ALT").Number);
    }

    [Theory]
    [InlineData("1001,7,120.5,1001X,37.5", ParseError.UnknownStream)]
    [InlineData("1001,7,120.5,1001C", ParseError.FieldCountMismatch)]
    [InlineData("1001,7,120.5,1001C,37.5,1001,8", ParseError.FieldCountMismatch)]
    [InlineData("1001,7,high,1001C,37.5", ParseError.NumericError)]
    [InlineData("1001,7,120.5,1001C,95", ParseError.NumericError)]
    [InlineData("2002,7,120.5,2002C,37.5", ParseError.TeamIdMismatch)]
    public void Bad_Frames_Are_Rejected(string line, ParseError expected)
    {
        ParseResult result = Parser(team: 1001).Parse(line);

        Assert.False(result.Success);
        Assert.Equal(expected, result.Error);
    }

    [Theory]
    [InlineData("\"type\": \"double\", \"unit\": \"m\", \"role\": \"altitude\"", "\"unit\": \"m\", \"role\": \"altitude\"", "needs type int or double")]
    [InlineData("\"requireFieldCount\": 0", "\"requireFieldCount\": 33", "requireFieldCount to 0")]
    [InlineData("\"matchIndex\": 3, \"matchSuffix\": \"C\"", "\"matchSuffix\": \"C\"", "no matchIndex")]
    [InlineData("\"matchIndex\": 3, \"matchSuffix\": \"C\",", "", "must be the last one")]
    [InlineData("\"name\": \"payload\",", "\"name\": \"payload\", \"exportFile\": \"Flight_{team}_container.csv\",", "same CSV file")]
    [InlineData("\"name\": \"payload\",", "\"name\": \"payload\", \"exportFile\": \"..\\\\x.csv\",", "plain .csv file name")]
    [InlineData("\"name\": \"payload\",", "\"name\": \"payload\", \"fieldCount\": 2,", "smaller than its highest")]
    [InlineData("\"name\": \"two sources\",", "\"name\": \"two sources\", \"container\": [ { \"field\": \"altitude\", \"index\": 0 } ],", "not both")]
    public void Mistakes_That_Would_Read_Wrong_Values_Are_Refused(string find, string replace, string reason)
    {
        Assert.Contains(find, Json);
        var loader = new ProfileLoader();

        MissionProfile? profile = loader.FromJson(Json.Replace(find, replace));

        Assert.Null(profile);
        Assert.Contains(reason, loader.LastError);
    }

    [Fact]
    public void A_Checksum_In_The_Last_Column_Works_For_Any_Stream_Length()
    {
        var loader = new ProfileLoader();
        MissionProfile? profile = loader.FromJson(Json
            .Replace("\"requireFieldCount\": 0",
                "\"requireFieldCount\": 0, \"checksum\": { \"kind\": \"sum8\", \"lastField\": true, \"format\": \"decimal\" }")
            .Replace("\"name\": \"payload\",", "\"name\": \"payload\", \"fieldCount\": 5,"));
        Assert.True(profile is not null, loader.LastError);
        var parser = new TelemetryParser(profile!.ToParserOptions(), profile.ToTelemetrySchema());

        const string body = "1001,3,9.81,1001P";
        int sum = body.Sum(c => c) % 256;

        Assert.True(parser.Parse($"{body},{sum}").Success);
        Assert.Equal(ParseError.ChecksumMismatch, parser.Parse($"{body},{(sum + 1) % 256}").Error);
    }
}
