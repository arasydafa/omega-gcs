using System.Globalization;
using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// The opt-in legacy gate and culture safety.
/// </summary>
public class LegacyAndCultureTests
{
    [Fact]
    public void Legacy_Gate_Is_Off_By_Default()
    {
        // Line 8 has a 2-digit SP1 packet count ("45") at index 21, which the legacy
        // length check rejects. Default options must accept it.
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
        Assert.Equal(45, result.Packet!.Payloads[0].PacketCount);
    }

    [Fact]
    public void Legacy_Gate_Reproduces_The_Base_Repo_Length_Checks()
    {
        var parser = new TelemetryParser(new ParserOptions { LegacyLengthValidation = true });

        var rejected = parser.Parse(TestData.InoLine8);

        Assert.False(rejected.Success);
        Assert.Equal(ParseError.LegacyValidationFailed, rejected.Error);
        Assert.Contains("21=", rejected.Message, StringComparison.Ordinal);

        var accepted = parser.Parse(TestData.InoLine10);

        Assert.True(accepted.Success, accepted.Message);
        Assert.Equal(112.7831d, accepted.Packet!.Container.Longitude);
    }

    [Fact]
    public void Legacy_Gate_Uses_The_Configurable_TeamId_Not_A_Hardcoded_One()
    {
        var parser = new TelemetryParser(new ParserOptions
        {
            LegacyLengthValidation = true,
            ExpectedTeamId = 2722,
        });

        Assert.True(parser.Parse(TestData.InoLine10).Success);

        var otherTeam = parser.Parse(TestData.WithField(TestData.InoLine10, 0, "9999"));

        Assert.False(otherTeam.Success);
        Assert.Equal(ParseError.TeamIdMismatch, otherTeam.Error);
    }

    [Fact]
    public void Numbers_Are_Read_With_The_Invariant_Culture()
    {
        // Under tr-TR a comma is the decimal separator, so a culture-sensitive parse of
        // "1.06" would yield 106 (or fail). Timestamps like "15:00:10" are carried as text.
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");

            var result = new TelemetryParser().Parse(TestData.InoLine8);

            Assert.True(result.Success, result.Message);
            Assert.Equal(1.06d, result.Packet!.Container.Voltage);
            Assert.Equal(-7.2802d, result.Packet.Container.Latitude);
            Assert.Equal(112.7831d, result.Packet.Container.Longitude);
            Assert.Equal(62.8d, result.Packet.Container.GpsAltitude);
            Assert.Equal(29.7d, result.Packet.Payloads[0].Temperature);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
