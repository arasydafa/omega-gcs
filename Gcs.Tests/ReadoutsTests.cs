using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Core.Units;

namespace Gcs.Tests;

public sealed class ReadoutsTests
{
    private static readonly ReadoutDefinition[] Catalog =
    {
        new(Readouts.Voltage, "Voltage", "V", "container", "voltage"),
        new(Readouts.Temperature, "Temp", "C", "container", "temperature"),
        new(Readouts.Packets, "Packets", "", "container", "packetCount"),
        new("custom:fuel", "Fuel", "%", "container", "fuel"),
    };

    [Fact]
    public void A_Saved_Choice_Drops_Unknown_Ids_And_Falls_Back_To_The_Defaults()
    {
        Assert.Equal(new[] { "custom:fuel" },
            Readouts.Select(Catalog, new[] { "gone", "custom:fuel" }).Select(item => item.Id));
        Assert.Equal(Readouts.Defaults, Readouts.Select(Catalog, new[] { "gone" }).Select(item => item.Id));
        Assert.Equal(Readouts.Defaults, Readouts.Select(Catalog, null).Select(item => item.Id));
    }

    [Fact]
    public void Reads_A_Custom_Field_From_The_Frame()
    {
        var packet = new TelemetryPacket
        {
            RawLine = string.Empty,
            RawFields = System.Array.Empty<string>(),
            Container = new ContainerTelemetry
            {
                CustomFields = new[] { new CustomFieldValue { Name = "fuel", IsNumeric = true, Number = 41.5 } },
            },
        };

        Assert.Equal("41.5", Readouts.Read(Catalog[3], packet, UnitSystem.Metric));
    }

    [Fact]
    public void A_Built_In_Readout_Finds_Its_Limit_Under_The_Streams_Own_Column_Name()
    {
        var profile = new MissionProfile
        {
            Streams = new[]
            {
                new StreamDefinition
                {
                    Name = "main",
                    Fields = new[] { new StreamField { Name = "BATT_V", Role = FieldRoles.Voltage } },
                },
            },
        };
        var packet = new TelemetryPacket
        {
            RawLine = string.Empty,
            RawFields = System.Array.Empty<string>(),
            Container = new ContainerTelemetry(),
            Stream = "main",
        };

        Assert.Equal(("main", "BATT_V"), Readouts.LimitTarget(Catalog[0], profile, packet));
        Assert.Equal(("container", "fuel"), Readouts.LimitTarget(Catalog[3], profile, packet));
    }
}
