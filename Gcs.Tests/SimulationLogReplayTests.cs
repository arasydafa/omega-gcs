using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;
using Gcs.Simulation;

namespace Gcs.Tests;

/// <summary>
/// Simulation = replay of a recorded flight log matching the field definitions: the
/// container log and its payload siblings are matched column by column (display label,
/// then the canonical logger names) and rebuilt into wire frames carrying the profile's
/// positions, envelope, delimiter and scale, which replay through the normal parse
/// pipeline. Bare frame files keep the legacy rules covered by SimulationCsvImportTests.
/// </summary>
[Collection("Simulation")]
public class SimulationLogReplayTests : SimulationTestBase
{
    /// <summary>Header as the logger writes it (the line break is the WriteLine, not part of the header line).</summary>
    private const string ContainerHeaderLine =
        "Team ID, Mission Time, Packet Count, Packet Type, Mode, SP1 Released, SP2 Released, Altitude, " +
        "Temperature, Voltage, GPS Time, GPS Latitude, GPS Longitude, GPS Altitude, GPS Satellites, " +
        "Software State, SP1 Packet Count, SP2 Packet Count, CMD Echo ";

    private const string PayloadHeaderLine =
        "Team ID, Mission Time, Packet Count, Packet Type, SP Altitude, SP Temperature, SP Rotation Rate ";

    private const string ContainerRow0 =
        "2722,15:00:16,106,C,F,N,N,350,29.5,1.06,03:00:16,-7.2802,112.7831,62.8,6,SP2Release,51,26,SP2XON,";

    private const string ContainerRow1 =
        "2722,15:00:17,107,C,F,N,N,346,29.1,1.06,03:00:17,-7.2805,112.7836,62.9,6,SP2Release,51,26,SP2XON,";

    private const string Sp1Row0 = "2722,15:00:16,106,C,435,29.9,0,";
    private const string Sp1Row1 = "2722,15:00:17,107,C,432,30.1,0,";
    private const string Sp2Row0 = "2722,15:00:16,106,C,400,28.4,0,";
    private const string Sp2Row1 = "2722,15:00:17,107,C,398,28.6,0,";

    private static ParseResult Parse(MissionProfile profile, string frame)
        => new TelemetryParser(profile.ToParserOptions(), profile.ToTelemetrySchema()).Parse(frame);

    private string WriteContainerLog(params string[] rows)
        => WriteCsv("FLIGHT_2722_C.csv", [ContainerHeaderLine, .. rows]);

    private string WritePayloadLog(int number, params string[] rows)
        => WriteCsv($"FLIGHT_2722_SP{number}.csv", [PayloadHeaderLine, .. rows]);

    private static CsvTelemetrySource LoadLog(string path)
    {
        var source = new CsvTelemetrySource();
        Assert.True(source.Load(path), source.LastError);
        return source;
    }

    // ----- end to end --------------------------------------------------------

    [Fact]
    public void A_Container_Flight_Log_Replays_Through_The_Profile_End_To_End()
    {
        string container = WriteContainerLog(ContainerRow0, ContainerRow1);
        WritePayloadLog(1, Sp1Row0, Sp1Row1);
        WritePayloadLog(2, Sp2Row0, Sp2Row1);

        var profile = LegacyMissionProfile.Create();
        Assert.Empty(profile.Validate());

        var source = LoadLog(container);
        Assert.Equal(CsvFileLayout.ContainerLog, source.Layout);

        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(source, profile, container);

        Assert.Null(rebuilt.Error);
        Assert.Equal(0, rebuilt.SkippedRows);
        Assert.Equal(2, rebuilt.Rows.Count);

        string line = rebuilt.Rows[0].TelemetryLine;
        Assert.StartsWith("#", line, StringComparison.Ordinal);
        Assert.EndsWith("~", line, StringComparison.Ordinal);
        Assert.Equal("C", rebuilt.Rows[0].PacketType);

        // Team gate ON: the replayed frame must pass it like a live frame would.
        var parser = new TelemetryParser(profile.ToParserOptions(2722), profile.ToTelemetrySchema());
        ParseResult result = parser.Parse(line);
        Assert.True(result.Success, result.Message);

        ContainerTelemetry packet = result.Packet!.Container;
        Assert.Equal(350.0, packet.Altitude, 6);
        Assert.Equal(29.5, packet.Temperature, 6);
        Assert.Equal(-7.2802, packet.Latitude, 6);
        Assert.Equal(112.7831, packet.Longitude, 6);
        Assert.Equal(106, packet.PacketCount);
        Assert.Equal(2722, packet.TeamId);
        Assert.Equal("C", packet.PacketType);
        Assert.Equal("SP2Release", packet.SoftwareState);
        Assert.Equal("SP2XON", packet.CmdEcho);

        // Both payload blocks joined from their own files, row by row.
        Assert.Equal(2, result.Packet!.Payloads.Count);
        Assert.Equal(435.0, result.Packet.Payloads[0].Altitude, 6);
        Assert.Equal(29.9, result.Packet.Payloads[0].Temperature, 6);
        Assert.Equal("sp1", result.Packet.Payloads[0].Block);
        Assert.Equal(400.0, result.Packet.Payloads[1].Altitude, 6);
    }

    [Fact]
    public void The_Replay_Engine_Feeds_The_Rebuilt_Frame_Not_The_Log_Row()
    {
        string container = WriteContainerLog(ContainerRow0);
        WritePayloadLog(1, Sp1Row0);
        WritePayloadLog(2, Sp2Row0);

        var profile = LegacyMissionProfile.Create();
        var source = LoadLog(container);
        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(source, profile, container);
        Assert.Null(rebuilt.Error);

        var engine = new ReplayEngine();
        Assert.True(engine.Load(rebuilt.Rows), engine.LastError);

        ReplayFrameEventArgs? seen = null;
        engine.FrameEmitted += (_, args) => seen = args;

        Assert.True(engine.StepOnce());
        Assert.NotNull(seen);
        Assert.Equal(rebuilt.Rows[0].TelemetryLine, seen!.TelemetryLine);
        Assert.NotEqual(rebuilt.Rows[0].RawLine, seen.TelemetryLine);
        Assert.Equal("C", seen.PacketType);

        ParseResult result = Parse(profile, seen.TelemetryLine);
        Assert.True(result.Success, result.Message);
    }

    [Fact]
    public void A_Remapped_And_Scaled_Field_Comes_Back_At_The_Profile_Position()
    {
        // Altitude is logged in the canonical column but bound at index 33 with a
        // cm→m style scale: the rebuild must place canonical/scale there, not at 7.
        var legacy = LegacyMissionProfile.Create();
        var profile = legacy with
        {
            Payloads = [],
            Wire = new WireProfile { RequireFieldCount = 0 },
            Container = legacy.Container
                .Select(b => b.Field == "altitude" ? b with { Index = 33, Scale = 0.01 } : b)
                .ToArray(),
        };
        Assert.Empty(profile.Validate());

        string container = WriteContainerLog(ContainerRow0);
        var source = LoadLog(container);
        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(source, profile, container);

        Assert.Null(rebuilt.Error);
        Assert.Equal(0, rebuilt.SkippedRows);

        ParseResult result = Parse(profile, rebuilt.Rows[0].TelemetryLine);
        Assert.True(result.Success, result.Message);
        Assert.Equal(350.0, result.Packet!.Container.Altitude, 6);
    }

    [Fact]
    public void A_Semicolon_Profile_Replays_Quoted_Text_With_Its_Commas()
    {
        // A text value may contain a comma only on a non-comma wire. The logger CSV-quotes
        // such a cell; the rebuild must write it back unquoted into a ';' frame intact.
        var legacy = LegacyMissionProfile.Create();
        var profile = legacy with
        {
            Payloads = [],
            Wire = new WireProfile { Delimiter = ";", RequireFieldCount = 21 },
            Container =
            [
                .. legacy.Container,
                new FieldBinding
                {
                    Field = "fuelTemp",
                    Index = 19,
                    Type = "double",
                    Label = "Fuel Temperature",
                },
                new FieldBinding { Field = "callsign", Index = 20 },
            ],
        };
        Assert.Empty(profile.Validate());

        string path = WriteCsv(
            "FLIGHT_2722_C.csv",
            ContainerHeaderLine + ", Fuel Temperature, Callsign",
            ContainerRow0 + "42.5,\"a,b\",");

        var source = LoadLog(path);
        Assert.Equal(CsvFileLayout.ContainerLog, source.Layout);
        Assert.Equal("a,b", source.Rows[0].Fields[20]);

        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(source, profile, path);

        Assert.Null(rebuilt.Error);
        Assert.Equal(0, rebuilt.SkippedRows);

        ParseResult result = Parse(profile, rebuilt.Rows[0].TelemetryLine);
        Assert.True(result.Success, result.Message);

        ContainerTelemetry packet = result.Packet!.Container;
        Assert.Equal(
            new[] { "fuelTemp", "callsign" },
            packet.CustomFields.Select(field => field.Name).ToArray());
        Assert.Equal(42.5, packet.CustomFields[0].Number);
        Assert.Equal("a,b", packet.CustomFields[1].Text);
        Assert.Equal(350.0, packet.Altitude, 6);
    }

    // ----- failure modes -----------------------------------------------------

    [Fact]
    public void A_Missing_Payload_Log_Surfaces_An_Error_Naming_The_File()
    {
        string container = WriteContainerLog(ContainerRow0);

        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(
            LoadLog(container), LegacyMissionProfile.Create(), container);

        Assert.NotNull(rebuilt.Error);
        Assert.Contains("FLIGHT_2722_SP1.csv", rebuilt.Error, StringComparison.Ordinal);
        Assert.Empty(rebuilt.Rows);
    }

    [Fact]
    public void Importing_A_Payload_Log_Instead_Of_The_Container_Is_Rejected_With_Guidance()
    {
        string payload = WritePayloadLog(1, Sp1Row0);
        var source = LoadLog(payload);
        Assert.Equal(CsvFileLayout.PayloadLog, source.Layout);

        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(
            source, LegacyMissionProfile.Create(), payload);

        Assert.NotNull(rebuilt.Error);
        Assert.Contains("container", rebuilt.Error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rows_That_Cannot_Fill_The_Profile_Are_Skipped_Not_Replayed_As_Garbage()
    {
        // "not-a-number" in the altitude cell makes the frame unparsable; such a row is
        // counted instead of emitted, and a file of nothing but bad rows fails the import.
        string container = WriteContainerLog(
            ContainerRow0,
            "2722,15:00:17,107,C,F,N,N,not-a-number,29.1,1.06,03:00:17,-7.2805,112.7836,62.9,6,SP2Release,51,26,SP2XON,");
        WritePayloadLog(1, Sp1Row0, Sp1Row1);
        WritePayloadLog(2, Sp2Row0, Sp2Row1);

        var profile = LegacyMissionProfile.Create();
        var source = LoadLog(container);
        ReplayRebuildResult rebuilt = LogFrameRebuilder.Rebuild(source, profile, container);

        Assert.Null(rebuilt.Error);
        Assert.Equal(1, rebuilt.SkippedRows);
        Assert.Single(rebuilt.Rows);

        string onlyBad = WriteCsv(
            "FLIGHT_2722_C.csv",
            ContainerHeaderLine,
            "2722,15:00:17,107,C,F,N,N,not-a-number,29.1,1.06,03:00:17,-7.2805,112.7836,62.9,6,SP2Release,51,26,SP2XON,");
        WritePayloadLog(1, Sp1Row1);
        WritePayloadLog(2, Sp2Row1);

        ReplayRebuildResult failed = LogFrameRebuilder.Rebuild(LoadLog(onlyBad), profile, onlyBad);

        Assert.NotNull(failed.Error);
        Assert.Equal(1, failed.SkippedRows);
        Assert.Empty(failed.Rows);
    }

    // ----- file shape --------------------------------------------------------

    [Fact]
    public void A_Cp1252_Flight_Log_Is_Read_Back_In_Its_Own_Encoding()
    {
        string text = ContainerHeaderLine + "\n"
            + "2722,15:00:16,106,C,F,N,N,350,29.5,1.06,03:00:16,-7.2802,112.7831,62.8,6,SP2Release,51,26,They’re ready,";
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, "FLIGHT_2722_C.csv");
        File.WriteAllBytes(path, Cp1252.Instance.GetBytes(text));

        var source = LoadLog(path);

        Assert.Equal(CsvFileLayout.ContainerLog, source.Layout);
        Assert.Equal("They’re ready", source.Rows[0].Fields[18]);
    }

    [Fact]
    public void The_Logger_Header_Is_Recognised_Even_With_Its_Written_Line_Break()
    {
        // TelemetryCsvLogger writes the header const including the trailing newline and
        // a space after the last column; both must still detect and map.
        string path = WriteCsv("FLIGHT_2722_C.csv", TelemetryCsvLogger.ContainerHeader + ContainerRow0);
        var source = LoadLog(path);
        Assert.Equal(CsvFileLayout.ContainerLog, source.Layout);
        Assert.Equal(3, source.PacketTypeColumn);
    }

    [Fact]
    public void Csv_Split_Honours_Quotes_And_Matches_The_Legacy_Split_Otherwise()
    {
        Assert.Equal(new[] { "a,b", "c" }, CsvTelemetrySource.SplitCsvLine("\"a,b\",c"));
        Assert.Equal(
            new[] { "x", "say \"hi\"", "y" },
            CsvTelemetrySource.SplitCsvLine("x,\"say \"\"hi\"\"\",y"));
        Assert.Equal(new[] { "a", "b", "" }, CsvTelemetrySource.SplitCsvLine("a,b,"));
        Assert.Equal(TestData.InoLine8.Split(','), CsvTelemetrySource.SplitCsvLine(TestData.InoLine8));
    }
}
