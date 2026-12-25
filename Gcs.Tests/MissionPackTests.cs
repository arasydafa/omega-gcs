using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Gcs.Logging;

namespace Gcs.Tests;

/// <summary>
/// The shipped mission packs: two very different missions that run from a profile file
/// alone, with no code of their own.
/// </summary>
public class MissionPackTests
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Profiles");

    private const string Container =
        "1000C,12.345,7,2,F,101.5,100100,25.1,7.4,120,0x0,ASCENT,CXON";

    private const string PocketQube =
        "1000P,F,12.5,3,2,99.5,24.0,100120,3.9,80,10:11:12,120.0,37.2,-80.4,9," +
        "0.1,0.2,0.3,0.001,0.002,9.810,10,20,30,4.10,4.05,0x3,CXON,0.5,42";

    private static MissionProfile Load(string file)
    {
        var loader = new ProfileLoader();
        MissionProfile? profile = loader.FromJson(File.ReadAllText(Path.Combine(Folder, file)));
        Assert.True(profile is not null, loader.LastError);
        return profile!;
    }

    private static TelemetryParser Parser(MissionProfile profile, int? team = null)
        => new(profile.ToParserOptions(team), profile.ToTelemetrySchema());

    [Fact]
    public void Every_Shipped_Profile_Is_Listed_As_Built_In_And_Valid()
    {
        var catalog = new ProfileCatalog(Path.Combine(Folder, "none"), Folder);

        List<ProfileCatalogEntry> shipped = catalog.Scan().Where(entry => entry.FilePath is not null).ToList();

        Assert.Equal(2, shipped.Count);
        Assert.All(shipped, entry => Assert.True(entry.IsValid && entry.IsBuiltIn, entry.Error));
    }

    [Fact]
    public void The_CanSat_Pack_Reads_Both_Vehicles()
    {
        TelemetryParser parser = Parser(Load("cansat-2027.json"), team: 1000);

        ParseResult container = parser.Parse(Container);
        ParseResult payload = parser.Parse(PocketQube);

        Assert.True(container.Success, container.Message);
        Assert.True(container.Packet!.IsPrimary);
        Assert.Equal(101.5, container.Packet.Container.Altitude);
        Assert.Equal("ASCENT", container.Packet.Container.SoftwareState);
        Assert.False(container.Packet.Has(FieldRoles.Latitude));

        Assert.True(payload.Success, payload.Message);
        Assert.False(payload.Packet!.IsPrimary);
        Assert.Equal(37.2, payload.Packet.Container.Latitude);
        Assert.Equal(9, payload.Packet.Container.GpsSatellites);
    }

    [Fact]
    public void The_CanSat_Pack_Writes_The_Judge_Files()
    {
        MissionProfile profile = Load("cansat-2027.json");
        TelemetryParser parser = Parser(profile);
        string folder = Directory.CreateTempSubdirectory("omega-pack-").FullName;

        using (var logger = new TelemetryCsvLogger(
            new CsvLogOptions { Directory = folder, TeamId = 1000 }, profile))
        {
            Assert.True(logger.Start(CsvLogKind.Container));
            logger.Write(parser.Parse(Container).Packet!);
            logger.Write(parser.Parse(PocketQube).Packet!);
        }

        string[] containerFile = File.ReadAllLines(Path.Combine(folder, "Flight_1000C.csv"));
        string[] payloadFile = File.ReadAllLines(Path.Combine(folder, "Flight_1000P.csv"));
        Assert.Equal(
            "ID,MISSION_TIME,PACKET_COUNT,COMMAND_COUNT,MODE,ALTITUDE,PRESSURE,TEMPERATURE," +
            "BATT_V,BATT_I,MECH_STATE,STATE,CMD_ECHO",
            containerFile[0]);
        Assert.Equal(Container, containerFile[1]);
        Assert.StartsWith("ID,MODE,MISSION_TIME,PACKET_COUNT", payloadFile[0]);
        Assert.Equal(PocketQube, payloadFile[1]);
    }

    [Fact]
    public void Columns_The_Profile_Does_Not_Name_Still_Reach_The_File()
    {
        var loader = new ProfileLoader();
        MissionProfile? profile = loader.FromJson("""
            {
              "version": 1, "name": "spare", "wire": { "header": "", "footer": "", "requireFieldCount": 0 },
              "streams": [ { "name": "s", "fieldCount": 3, "exportFile": "s.csv",
                             "fields": [ { "name": "B", "index": 1 } ] } ]
            }
            """);
        Assert.True(profile is not null, loader.LastError);
        string folder = Directory.CreateTempSubdirectory("omega-pack-").FullName;

        using (var logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = folder }, profile))
        {
            logger.Start(CsvLogKind.Container);
            logger.Write(Parser(profile!).Parse("x,y,z").Packet!);
        }

        Assert.Equal(["COL_1,B,COL_3", "x,y,z"], File.ReadAllLines(Path.Combine(folder, "s.csv")));
    }

    [Theory]
    [InlineData("$", "", "$1;2", "1;2")]
    [InlineData("", "~", "1;2~", "1;2")]
    public void A_One_Sided_Envelope_Is_Accepted(string header, string footer, string line, string body)
    {
        var parser = new TelemetryParser(
            new ParserOptions { Header = header, Footer = footer, Delimiter = FieldDelimiter.Semicolon, RequireFieldCount = 0 },
            new TelemetrySchema
            {
                Container = [],
                Payloads = [],
                Streams = [new StreamDefinition { Name = "s", Fields = [new StreamField { Name = "a", Index = 0 }] , FieldCount = 2 }],
            });

        ParseResult result = parser.Parse(line);

        Assert.True(result.Success, result.Message);
        Assert.Equal(body, string.Join(';', result.Fields!));
    }

    [Fact]
    public void Preflight_Only_Asks_For_What_The_Primary_Source_Reports()
    {
        MissionProfile cansat = Load("cansat-2027.json");
        MissionProfile rocket = Load("rocket-example.json");
        MissionProfile legacy = LegacyMissionProfile.Create();

        Assert.False(cansat.PrimaryReports(FieldRoles.Latitude, "latitude"));
        Assert.True(rocket.PrimaryReports(FieldRoles.Latitude, "latitude"));
        Assert.True(legacy.PrimaryReports(FieldRoles.Latitude, "latitude"));
    }

    [Fact]
    public void The_Rocket_Pack_Uses_Its_Own_Wire_Format()
    {
        TelemetryParser parser = Parser(Load("rocket-example.json"), team: 1000);

        ParseResult result = parser.Parse("$12.5;40;BOOST;310.2;88.1;35.0;-6.9;107.6;11;7.9");

        Assert.True(result.Success, result.Message);
        Assert.Equal(310.2, result.Packet!.Container.Altitude);
        Assert.Equal(-6.9, result.Packet.Container.Latitude);
        Assert.Equal("BOOST", result.Packet.Container.SoftwareState);
    }
}
