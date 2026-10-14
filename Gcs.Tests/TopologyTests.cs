using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;

namespace Gcs.Tests;

/// <summary>
/// Container/payload topology: the container block is always present, payloads are
/// 0..N as declared by the mission profile. These tests pin the three real missions —
/// container only, container + 1 payload, container + N payloads — end to end from
/// profile validation through parsing into the CSV log file names.
/// </summary>
public class TopologyTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));

    public TopologyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ----- profile builders -------------------------------------------------

    /// <summary>Container: time / packet count / altitude at 0..2; payloads start at 3.</summary>
    private static MissionProfile ProfileWith(params PayloadBinding[] payloads) => new()
    {
        Name = "Topology test wire",
        Wire = new WireProfile
        {
            Header = string.Empty,
            Footer = string.Empty,
            Delimiter = ";",
            RequireFieldCount = 0,
        },
        Container =
        [
            new FieldBinding { Field = "missionTime", Index = 0 },
            new FieldBinding { Field = "packetCount", Index = 1 },
            new FieldBinding { Field = "altitude", Index = 2 },
        ],
        Payloads = payloads,
    };

    private static readonly string[] PayloadFieldNames =
        ["teamId", "missionTime", "packetCount", "packetType", "altitude", "temperature", "rotationRate"];

    /// <summary>A payload block of all seven canonical fields starting at <paramref name="startIndex"/>.</summary>
    private static PayloadBinding Block(string name, string label, int startIndex)
    {
        var fields = new List<FieldBinding>(PayloadFieldNames.Length);

        for (int i = 0; i < PayloadFieldNames.Length; i++)
            fields.Add(new FieldBinding { Field = PayloadFieldNames[i], Index = startIndex + i });

        return new PayloadBinding { Name = name, Label = label, Fields = fields };
    }

    /// <summary>The matching wire line: container (3) + seven fields per payload.</summary>
    private static string Line(int payloadCount)
    {
        var parts = new List<string> { "15:00:10", "0100", "380" };

        for (int i = 0; i < payloadCount; i++)
            parts.AddRange(["2722", "15:00:10", "0001", $"SP{i + 1}", "435", "29.7", "37"]);

        return string.Join(";", parts);
    }

    private static TelemetryPacket Parse(MissionProfile profile, string line)
    {
        var result = new TelemetryParser(profile.ToParserOptions(), profile.ToTelemetrySchema()).Parse(line);
        Assert.True(result.Success, result.Message);
        return result.Packet!;
    }

    // ----- 0 / 1 / N payloads end to end -----------------------------------

    [Fact]
    public void A_Container_Only_Profile_Is_Valid_And_Parses_With_Zero_Payloads()
    {
        var profile = ProfileWith();

        Assert.Empty(profile.Validate());

        var packet = Parse(profile, Line(0));

        Assert.Empty(packet.Payloads);
        Assert.Equal(380.0, packet.Container.Altitude);
    }

    [Fact]
    public void A_Single_Payload_Profile_Parses_Exactly_One_Payload()
    {
        var profile = ProfileWith(Block("science", string.Empty, startIndex: 3));

        Assert.Empty(profile.Validate());

        var packet = Parse(profile, Line(1));

        var payload = Assert.Single(packet.Payloads);
        Assert.Equal("science", payload.Block);
        Assert.Equal("SP1", payload.PacketType);
        Assert.Equal(435.0, payload.Altitude);
    }

    [Fact]
    public void A_Three_Payload_Profile_Parses_Three_Payloads_In_Profile_Order()
    {
        // Free-form block names: none of sp1/sp2 — any unique name is a legal topology.
        var profile = ProfileWith(
            Block("releasable", string.Empty, startIndex: 3),
            Block("science", "Science Bay", startIndex: 10),
            Block("camera", string.Empty, startIndex: 17));

        Assert.Empty(profile.Validate());

        var packet = Parse(profile, Line(3));

        Assert.Equal(3, packet.Payloads.Count);
        Assert.Equal(
            new[] { "releasable", "science", "camera" },
            packet.Payloads.Select(p => p.Block).ToArray());
        Assert.Equal("SP3", packet.Payloads[2].PacketType);
        Assert.Equal(435.0, packet.Payloads[2].Altitude);
        Assert.Equal(37.0, packet.Payloads[1].RotationRate);
    }

    // ----- labels -----------------------------------------------------------

    [Fact]
    public void Payload_Labels_Fall_Back_To_Payload_N_And_Can_Be_Custom()
    {
        var unlabeled = Block("science", string.Empty, 3);
        var labeled = Block("science", "  Science Bay  ", 3);

        Assert.Equal("Payload 1", unlabeled.DisplayLabel(0));
        Assert.Equal("Payload 3", unlabeled.DisplayLabel(2));
        Assert.Equal("Science Bay", labeled.DisplayLabel(0));
    }

    // ----- validation -------------------------------------------------------

    [Fact]
    public void The_Container_Block_Is_Mandatory()
    {
        var profile = ProfileWith() with { Container = [] };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("container block is mandatory", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Duplicate_And_Empty_Payload_Block_Names_Are_Reported()
    {
        var duplicate = ProfileWith(Block("science", string.Empty, 3), Block("science", string.Empty, 10));
        var empty = ProfileWith(Block("  ", string.Empty, 3));

        Assert.Contains(duplicate.Validate(), e => e.Contains("declared more than once"));
        Assert.Contains(empty.Validate(), e => e.Contains("empty name"));
    }

    [Fact]
    public void A_Limit_Scope_May_Target_A_Declared_Payload_Block()
    {
        var profile = ProfileWith(Block("science", string.Empty, 3)) with
        {
            Limits = [new FieldLimit { Scope = "science", Field = "rotationRate", Min = 0, Max = 10 }],
        };

        Assert.DoesNotContain(profile.Validate(), e => e.Contains("limit scope"));

        var unknownScope = profile with
        {
            Limits = [new FieldLimit { Scope = "mystery", Field = "rotationRate", Min = 0, Max = 10 }],
        };

        Assert.Contains(unknownScope.Validate(), e => e.Contains("Unknown limit scope 'mystery'"));
    }

    // ----- CSV log topology -------------------------------------------------

    [Fact]
    public void StartAll_Opens_Exactly_One_Log_Per_Declared_Payload()
    {
        var logger = new TelemetryCsvLogger(new CsvLogOptions
        {
            Directory = _dir,
            TeamId = 2722,
            PayloadCount = 3,
        });

        using (logger)
        {
            logger.StartAll();

            Assert.True(File.Exists(logger.FilePath(CsvLogKind.Container)));
            Assert.True(File.Exists(logger.FilePath(CsvLogKind.Payload(0))));
            Assert.True(File.Exists(logger.FilePath(CsvLogKind.Payload(1))));
            Assert.True(File.Exists(logger.FilePath(CsvLogKind.Payload(2))));
            Assert.Equal("FLIGHT_2722_SP3.csv", Path.GetFileName(logger.FilePath(CsvLogKind.Payload(2))));
            Assert.Equal(4, logger.EnabledKinds.Count);
            Assert.Contains(CsvLogKind.Payload(2), logger.EnabledKinds);

            logger.Write(Parse(ProfileWith(
                Block("a", string.Empty, 3),
                Block("b", string.Empty, 10),
                Block("c", string.Empty, 17)), Line(3)));

            Assert.Equal(1, logger.RowsWritten(CsvLogKind.Container));
            Assert.Equal(1, logger.RowsWritten(CsvLogKind.Payload(0)));
            Assert.Equal(1, logger.RowsWritten(CsvLogKind.Payload(1)));
            Assert.Equal(1, logger.RowsWritten(CsvLogKind.Payload(2)));
        }
    }

    [Fact]
    public void A_Container_Only_Logger_Starts_And_Writes_Just_The_Container_Log()
    {
        var logger = new TelemetryCsvLogger(new CsvLogOptions
        {
            Directory = _dir,
            TeamId = 2722,
            PayloadCount = 0,
        });

        using (logger)
        {
            logger.StartAll();

            Assert.True(File.Exists(logger.FilePath(CsvLogKind.Container)));
            Assert.False(File.Exists(logger.FilePath(CsvLogKind.Payload(0))));
            Assert.Equal(new[] { CsvLogKind.Container }, logger.EnabledKinds);

            logger.Write(Parse(ProfileWith(), Line(0)));

            Assert.Equal(1, logger.RowsWritten(CsvLogKind.Container));
            Assert.Equal(0, logger.RowsWritten(CsvLogKind.Payload(0)));
            Assert.False(File.Exists(logger.FilePath(CsvLogKind.Payload(0))));
        }
    }

    // ----- value semantics --------------------------------------------------

    [Fact]
    public void CsvLogKind_Identifies_The_Container_And_Every_Payload()
    {
        // default(T) is the safe member: the container log.
        Assert.True(default(CsvLogKind).IsContainer);
        Assert.True(CsvLogKind.Container.IsContainer);
        Assert.Equal(-1, CsvLogKind.Container.PayloadIndex);

        Assert.False(CsvLogKind.Payload(0).IsContainer);
        Assert.Equal(2, CsvLogKind.Payload(2).PayloadIndex);

        Assert.Equal("Container", CsvLogKind.Container.ToString());
        Assert.Equal("Payload 1", CsvLogKind.Payload(0).ToString());
        Assert.Equal("Payload 3", CsvLogKind.Payload(2).ToString());

        Assert.Throws<ArgumentOutOfRangeException>(() => { _ = CsvLogKind.Payload(-1); });
    }
}
