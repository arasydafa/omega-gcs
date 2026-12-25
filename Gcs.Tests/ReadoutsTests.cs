using Gcs.Core.Models;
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
}
