using System.Text;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;

namespace Gcs.Tests;

/// <summary>
/// Custom fields: any binding beyond the canonical container/payload sets. They parse
/// into the packet (typed, scaled, wire order), append their own columns to the CSV
/// logs, graph as numeric series and stay valid through JSON round-trips.
/// </summary>
public class CustomFieldTests
{
    /// <summary>Legacy 19-field container frame plus fuelTemp@19, callsign@20, pressure@21.</summary>
    private const string ContainerFrame =
        "2722,15:00:10,45,C,F,N,N,435,29.7,12.6,03:00:10,-7.2802,112.7831,450,12," +
        "ASCENT,45,20,SP1XON,87.5,OMEGA-1,101325";

    /// <summary>Reference 33-field frame from the .ino sample (payload part at 19..32).</summary>
    private const string PayloadFrame =
        "2722,15:00:10,0100,C,F,N,N,380,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6," +
        "SP2Release,0045,0020,SP2XON,2722,15:00:10,45,SP1,435,29.7,37," +
        "2722,15:00:10,20,SP2,400,30,35";

    private static readonly Encoding Cp1252 = Gcs.Logging.Cp1252.Instance;

    /// <summary>Legacy container + the given custom fields; wire requires exactly 22 fields.</summary>
    private static MissionProfile ContainerWith(params FieldBinding[] custom)
        => LegacyMissionProfile.Create() with
        {
            Payloads = [],
            Wire = new WireProfile { RequireFieldCount = 22 },
            Container = [.. LegacyMissionProfile.Create().Container, .. custom],
        };

    private static MissionProfile FuelProfile()
        => ContainerWith(
            new FieldBinding { Field = "fuelTemp", Index = 19, Type = "double", Unit = "C", Label = "Fuel Temperature" },
            new FieldBinding { Field = "callsign", Index = 20 },
            new FieldBinding { Field = "pressure", Index = 21, Type = "double", Scale = 0.01, Unit = "hPa" });

    private static ParseResult Parse(MissionProfile profile, string frame)
        => new TelemetryParser(profile.ToParserOptions(), profile.ToTelemetrySchema()).Parse(frame);

    // ----- parsing ----------------------------------------------------------

    [Fact]
    public void Custom_Fields_Parse_Into_The_Packet_In_Wire_Order()
    {
        var profile = FuelProfile();
        Assert.Empty(profile.Validate());

        var result = Parse(profile, ContainerFrame);

        Assert.True(result.Success, result.Message);
        ContainerTelemetry container = result.Packet!.Container;

        Assert.Equal(
            new[] { "fuelTemp", "callsign", "pressure" },
            container.CustomFields.Select(field => field.Name).ToArray());

        Assert.True(container.CustomFields[0].IsNumeric);
        Assert.Equal(87.5, container.CustomFields[0].Number);
        Assert.False(container.CustomFields[1].IsNumeric);
        Assert.Equal("OMEGA-1", container.CustomFields[1].Text);
        Assert.Equal(1013.25, container.CustomFields[2].Number); // scale applied

        // Canonical fields keep working alongside.
        Assert.Equal(435, container.Altitude);
        Assert.Equal("ASCENT", container.SoftwareState);
        Assert.Equal(2722, container.TeamId);
        Assert.Equal(45, container.PacketCount);
    }

    [Fact]
    public void Payload_Custom_Fields_Parse_Per_Block()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Wire = new WireProfile { RequireFieldCount = 34 },
            Payloads =
            [
                new PayloadBinding
                {
                    Name = "sp1",
                    Fields =
                    [
                        .. LegacyMissionProfile.Create().Payloads[0].Fields,
                        new FieldBinding { Field = "rpm", Index = 33, Type = "double", Unit = "rpm" },
                    ],
                },
            ],
        };
        Assert.Empty(profile.Validate());

        var result = Parse(profile, PayloadFrame + ",3600");

        Assert.True(result.Success, result.Message);
        Assert.Single(result.Packet!.Payloads);

        PayloadTelemetry payload = result.Packet.Payloads[0];
        Assert.Equal("sp1", payload.Block);
        Assert.True(payload.CustomFields.Single().IsNumeric);
        Assert.Equal(3600, payload.CustomFields.Single().Number);
        Assert.Equal("rpm", payload.CustomFields.Single().Name);
    }

    [Fact]
    public void An_Undeclared_Custom_Field_Behaves_As_Text_And_Never_Rejects()
    {
        var profile = new MissionProfile
        {
            Name = "Text default wire",
            Wire = new WireProfile { RequireFieldCount = 2 },
            Container =
            [
                new FieldBinding { Field = "missionTime", Index = 0 },
                new FieldBinding { Field = "flag", Index = 1 },
            ],
        };

        var result = Parse(profile, "15:00:10,N/A");

        Assert.True(result.Success, result.Message);
        CustomFieldValue field = result.Packet!.Container.CustomFields.Single();
        Assert.False(field.IsNumeric);
        Assert.Equal("N/A", field.Text);
        Assert.Equal(FieldKind.Text, MissionProfile.ResolveKind(profile.Container[1]));
    }

    [Fact]
    public void A_Declared_Numeric_Field_Rejects_A_Non_Numeric_Value()
    {
        var profile = new MissionProfile
        {
            Name = "Numeric gate wire",
            Wire = new WireProfile { RequireFieldCount = 2 },
            Container =
            [
                new FieldBinding { Field = "missionTime", Index = 0 },
                new FieldBinding { Field = "fuelTemp", Index = 1, Type = "double" },
            ],
        };

        var result = Parse(profile, "15:00:10,N/A");

        Assert.False(result.Success);
        Assert.Equal(ParseError.NumericError, result.Error);
        Assert.Contains("not a valid number", result.Message);
    }

    // ----- validation -------------------------------------------------------

    [Fact]
    public void An_Unknown_Field_Type_Is_Reported()
    {
        var profile = ContainerWith(new FieldBinding { Field = "fuelTemp", Index = 19, Type = "float" });

        Assert.Contains(profile.Validate(), e => e.Contains("unknown type 'float'"));
    }

    [Fact]
    public void A_Canonical_Field_Must_Keep_Its_Canonical_Kind()
    {
        var wrong = LegacyMissionProfile.Create() with
        {
            Payloads = [],
            Wire = new WireProfile { RequireFieldCount = 33 },
            Container =
            [
                .. LegacyMissionProfile.Create().Container
                    .Select(b => b.Field == "altitude" ? b with { Type = "text" } : b),
            ],
        };
        var matching = LegacyMissionProfile.Create() with
        {
            Payloads = [],
            Wire = new WireProfile { RequireFieldCount = 33 },
            Container =
            [
                .. LegacyMissionProfile.Create().Container
                    .Select(b => b.Field == "altitude" ? b with { Type = "double" } : b),
            ],
        };

        Assert.Contains(wrong.Validate(), e => e.Contains("'altitude' is a double field") && e.Contains("does not match"));
        Assert.DoesNotContain(matching.Validate(), e => e.Contains("does not match"));
    }

    [Fact]
    public void Commas_And_Line_Breaks_In_Names_Or_Labels_Are_Reported()
    {
        var badName = ContainerWith(new FieldBinding { Field = "fuel,temp", Index = 19 });
        var badLabel = ContainerWith(new FieldBinding { Field = "fuelTemp", Index = 19, Label = "Fuel, Temp" });

        Assert.Contains(badName.Validate(), e => e.Contains("Field name 'fuel,temp'") && e.Contains("commas"));
        Assert.Contains(badLabel.Validate(), e => e.Contains("Label 'Fuel, Temp'") && e.Contains("commas"));
    }

    [Fact]
    public void A_Limit_May_Target_A_Bound_Custom_Field()
    {
        var profile = FuelProfile() with
        {
            Limits = [new FieldLimit { Scope = "container", Field = "fuelTemp", Max = 100, Severity = "danger" }],
        };
        var unbound = FuelProfile() with
        {
            Limits = [new FieldLimit { Scope = "container", Field = "notOnWire" }],
        };

        Assert.Empty(profile.Validate());
        Assert.Contains(unbound.Validate(), e => e.Contains("Limit field 'notOnWire' is not a container field"));
    }

    // ----- schema / helpers -------------------------------------------------

    [Fact]
    public void The_Schema_Carries_The_Resolved_Kind_For_Every_Binding()
    {
        var schema = FuelProfile().ToTelemetrySchema();

        Assert.Equal(FieldKind.Double, schema.Container.Single(f => f.Name == "fuelTemp").Kind);
        Assert.Equal(FieldKind.Text, schema.Container.Single(f => f.Name == "callsign").Kind);

        // Canonical names resolve to their canonical kind even without a declared type.
        Assert.Equal(FieldKind.Double, schema.Container.Single(f => f.Name == "altitude").Kind);
        Assert.Equal(FieldKind.Int, schema.Container.Single(f => f.Name == "teamId").Kind);
    }

    [Fact]
    public void Custom_Field_Helpers_Follow_Wire_Order_And_Guard_Indices()
    {
        var profile = FuelProfile();

        Assert.Equal(
            new[] { "fuelTemp", "callsign", "pressure" },
            profile.CustomContainerFields().Select(b => b.Field).ToArray());
        Assert.Empty(profile.CustomPayloadFields(0));  // no payloads declared
        Assert.Empty(profile.CustomPayloadFields(-1));

        // The legacy wire declares none, so its file layout stays byte-identical.
        Assert.Empty(LegacyMissionProfile.Create().CustomContainerFields());
    }

    [Fact]
    public void Labels_And_Types_Survive_A_Json_Round_Trip()
    {
        var loader = new ProfileLoader();
        var original = FuelProfile();

        var reloaded = loader.FromJson(loader.ToJson(original));

        Assert.NotNull(reloaded);
        Assert.Null(loader.LastError);
        Assert.Empty(reloaded!.Validate());

        FieldBinding fuel = reloaded.Container.Single(b => b.Field == "fuelTemp");
        Assert.Equal("Fuel Temperature", fuel.Label);
        Assert.Equal("double", fuel.Type);
        Assert.Equal("C", fuel.Unit);
        Assert.Equal(19, fuel.Index);
    }

    // ----- CSV logging ------------------------------------------------------

    [Fact]
    public void The_Container_Log_Appends_Custom_Columns_After_The_Legacy_Ones()
    {
        var profile = FuelProfile();
        var result = Parse(profile, ContainerFrame);
        Assert.True(result.Success, result.Message);

        string file = LogContainer(profile, result.Packet!);

        string expectedHeader = TelemetryCsvLogger.ContainerHeader.TrimEnd('\n', ' ')
            + ", Fuel Temperature, callsign, pressure\n";
        string expectedRow =
            "2722,15:00:10,45,C,F,N,N,435,29.7,12.6,03:00:10,-7.2802,112.7831,450,12," +
            "ASCENT,45,20,SP1XON,87.5,OMEGA-1,1013.25,\n";

        Assert.Equal(expectedHeader + expectedRow, file);
    }

    [Fact]
    public void Custom_Text_Cells_Are_Quoted_When_They_Carry_A_Comma()
    {
        // The wire itself splits on ',' — a comma inside a value only exists on a
        // ';' or '|' delimited frame (or a future packet source), and the log must
        // keep the file rectangular for it.
        var profile = FuelProfile() with
        {
            Wire = new WireProfile { RequireFieldCount = 22, Delimiter = ";" },
        };

        const string frame =
            "2722;15:00:10;45;C;F;N;N;435;29.7;12.6;03:00:10;-7.2802;112.7831;450;12;" +
            "ASCENT;45;20;SP1XON;87.5;A,B;101325";

        var result = Parse(profile, frame);
        Assert.True(result.Success, result.Message);

        string file = LogContainer(profile, result.Packet!);

        Assert.Contains("87.5,\"A,B\",1013.25,\n", file, StringComparison.Ordinal);
    }

    [Fact]
    public void Payload_Logs_Use_Their_Own_Block_Columns()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Wire = new WireProfile { RequireFieldCount = 34 },
            Payloads =
            [
                new PayloadBinding
                {
                    Name = "sp1",
                    Fields =
                    [
                        .. LegacyMissionProfile.Create().Payloads[0].Fields,
                        new FieldBinding { Field = "rpm", Index = 33, Type = "double", Unit = "rpm" },
                    ],
                },
            ],
        };
        var result = Parse(profile, PayloadFrame + ",3600");
        Assert.True(result.Success, result.Message);

        string dir = NewTempDir();

        try
        {
            using var logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = dir, TeamId = 2722 }, profile);
            Assert.True(logger.Start(CsvLogKind.Payload(0)));
            logger.Write(result.Packet!);
            logger.Stop(CsvLogKind.Payload(0));

            string file = Cp1252.GetString(File.ReadAllBytes(logger.Options.FilePath(CsvLogKind.Payload(0))));
            string expectedHeader = TelemetryCsvLogger.PayloadHeader.TrimEnd('\n', ' ') + ", rpm\n";

            Assert.Equal(expectedHeader + "2722,15:00:10,45,SP1,435,29.7,37,3600,\n", file);
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    // ----- helpers ----------------------------------------------------------

    private static string LogContainer(MissionProfile profile, TelemetryPacket packet)
    {
        string dir = NewTempDir();

        try
        {
            using var logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = dir, TeamId = 2722 }, profile);
            Assert.True(logger.Start(CsvLogKind.Container));
            logger.Write(packet);
            logger.Stop(CsvLogKind.Container);

            return Cp1252.GetString(File.ReadAllBytes(logger.Options.FilePath(CsvLogKind.Container)));
        }
        finally
        {
            DeleteTempDir(dir);
        }
    }

    private static string NewTempDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));
        return dir;
    }

    private static void DeleteTempDir(string dir)
    {
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }
    }
}
