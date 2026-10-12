using System.Text.Json;
using System.Text.Json.Serialization;
using Gcs.Core.Parsing;

namespace Gcs.Tests;

/// <summary>
/// The console demo must print real data: same parser, JSON contract asserted here.
/// </summary>
public class JsonContractTests
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        WriteIndented = true,
    };

    [Fact]
    public void Serialized_Packet_Carries_Every_Field_The_Demo_Prints()
    {
        var result = new TelemetryParser().Parse(TestData.InoLine8);

        Assert.True(result.Success, result.Message);
        string json = JsonSerializer.Serialize(result.Packet, Options);

        foreach (string fragment in new[]
                 {
                     "\"teamId\": 2722",
                     "\"missionTime\": \"15:00:10\"",
                     "\"packetCount\": 100",
                     "\"mode\": \"F\"",
                     "\"voltage\": 1.06",
                     "\"latitude\": -7.2802",
                     "\"longitude\": 112.7831",
                     "\"gpsSatellites\": 6",
                     "\"cmdEcho\": \"SP2XON\"",
                     "\"rotationRate\": 37",
                 })
        {
            Assert.Contains(fragment, json, StringComparison.Ordinal);
        }
    }
}
