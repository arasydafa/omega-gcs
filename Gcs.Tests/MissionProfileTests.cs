using Gcs.Core.Parsing;
using Gcs.Core.Profile;
using Xunit;

namespace Gcs.Tests;

/// <summary>
/// The mission profile document: validation, conversion into parser runtime objects,
/// JSON round-trips, and the file fallback that keeps the station starting with zero
/// configuration.
/// </summary>
public class MissionProfileTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "omega-profile-tests-" + Guid.NewGuid().ToString("N"));

    public MissionProfileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Temp(string name) => Path.Combine(_dir, name);

    // ----- built-in legacy profile ------------------------------------------

    [Fact]
    public void The_Built_In_Legacy_Profile_Is_Valid()
    {
        var profile = LegacyMissionProfile.Create();

        Assert.Empty(profile.Validate());
    }

    [Fact]
    public void The_Legacy_Profile_Maps_onto_The_Legacy_Runtime_Objects()
    {
        var profile = LegacyMissionProfile.Create();

        // Wire section -> parser options.
        var options = profile.ToParserOptions();
        Assert.Equal("#", options.Header);
        Assert.Equal("~", options.Footer);
        Assert.Equal(FieldDelimiter.Comma, options.Delimiter);
        Assert.False(options.StrictEnvelope);
        Assert.Equal(33, options.RequireFieldCount);
        Assert.True(options.RejectNonPrintable);
        Assert.False(options.LegacyLengthValidation);
        Assert.Null(options.ExpectedTeamId);

        // Container/payload sections -> telemetry schema (the parity anchor).
        var schema = profile.ToTelemetrySchema();
        var legacy = TelemetrySchema.Legacy;

        Assert.Equal(
            legacy.Container.Select(f => (f.Name, f.Index)),
            schema.Container.Select(f => (f.Name, f.Index)));
        Assert.Equal(
            legacy.Payloads.SelectMany(b => b.Fields.Select(f => (b.Name, f.Name, f.Index))),
            schema.Payloads.SelectMany(b => b.Fields.Select(f => (b.Name, f.Name, f.Index))));
    }

    [Fact]
    public void A_Parser_Built_From_The_Legacy_Profile_Matches_The_Default_Parser()
    {
        var profile = LegacyMissionProfile.Create();
        var fromProfile = new TelemetryParser(
            profile.ToParserOptions(expectedTeamId: 2722), profile.ToTelemetrySchema());
        var byDefault = new TelemetryParser(new ParserOptions { ExpectedTeamId = 2722 });

        var a = fromProfile.Parse(TestData.InoLine8);
        var b = byDefault.Parse(TestData.InoLine8);

        Assert.True(a.Success, a.Message);
        Assert.True(b.Success, b.Message);
        Assert.Equal(b.Packet!.Container, a.Packet!.Container);
        Assert.Equal(b.Packet!.Payloads[0], a.Packet!.Payloads[0]);
        Assert.Equal(b.Packet!.Payloads[1], a.Packet!.Payloads[1]);
    }

    [Fact]
    public void The_Legacy_Command_Set_Renders_Byte_Exact_Legacy_Strings()
    {
        var commands = LegacyMissionProfile.Commands();

        var flightOn = commands.Single(c => c.Id == "flightOn");
        Assert.Equal(5, flightOn.SendCount);
        Assert.Equal("CMD,2722,CX,ON", flightOn.Render("2722"));

        var setTime = commands.Single(c => c.Id == "setTime");
        Assert.Equal(1, setTime.SendCount);
        Assert.Equal(
            "CMD,2722,ST,15:00:10",
            setTime.Render("2722", new Dictionary<string, string> { ["time"] = "15:00:10" }));

        // The station may run without a team id: the team segment disappears entirely.
        Assert.Equal("CMD,CX,ON", flightOn.Render(string.Empty));
    }

    // ----- JSON round-trip ---------------------------------------------------

    [Fact]
    public void The_Legacy_Profile_Survives_A_Json_Round_Trip()
    {
        var loader = new ProfileLoader();
        var original = LegacyMissionProfile.Create();

        var reloaded = loader.FromJson(loader.ToJson(original));

        Assert.NotNull(reloaded);
        Assert.Null(loader.LastError);
        Assert.Equal(original.Name, reloaded!.Name);
        Assert.Equal(original.ToParserOptions().RequireFieldCount, reloaded.ToParserOptions().RequireFieldCount);
        Assert.Equal(
            original.ToTelemetrySchema().Container.Select(f => (f.Name, f.Index, f.Scale)),
            reloaded.ToTelemetrySchema().Container.Select(f => (f.Name, f.Index, f.Scale)));
        Assert.Equal(
            original.Commands.Select(c => (c.Id, c.Template, c.SendCount)),
            reloaded.Commands.Select(c => (c.Id, c.Template, c.SendCount)));
    }

    // ----- foreign profile end to end ---------------------------------------

    /// <summary>A team-less, semicolon-delimited, centimetre-altitude wire format.</summary>
    private const string AlienJson =
        """
        {
          "version": 1,
          "name": "Alien test wire",
          "wire": {
            "header": "",
            "footer": "",
            "delimiter": ";",
            "requireFieldCount": 0
          },
          "container": [
            { "field": "missionTime", "index": 0 },
            { "field": "packetCount", "index": 1 },
            { "field": "altitude", "index": 2, "scale": 0.01, "unit": "cm" },
            { "field": "temperature", "index": 3 },
            { "field": "voltage", "index": 4 },
            { "field": "latitude", "index": 5 },
            { "field": "longitude", "index": 6 },
            { "field": "softwareState", "index": 7 }
          ],
          "payloads": [],
          "commands": [
            { "id": "ping", "label": "Ping", "template": "PING,{team}", "sendCount": 1 }
          ]
        }
        """;

    private const string AlienLine = "15:00:10;0100;3800;29.5;1.06;-7.2802;112.7831;ASCENT";

    [Fact]
    public void A_Foreign_Profile_Drives_The_Parser_End_To_End()
    {
        var profile = new ProfileLoader().FromJson(AlienJson);

        Assert.NotNull(profile);
        Assert.Empty(profile!.Validate());

        var parser = new TelemetryParser(profile.ToParserOptions(), profile.ToTelemetrySchema());
        var result = parser.Parse(AlienLine);

        Assert.True(result.Success, result.Message);
        Assert.Equal(38.0, result.Packet!.Container.Altitude, 6); // cm -> m
        Assert.Equal(0, result.Packet.Container.TeamId);          // no team field on the wire
        Assert.Equal("ASCENT", result.Packet.Container.SoftwareState);
    }

    [Fact]
    public void A_Foreign_Profile_Loads_From_A_File()
    {
        File.WriteAllText(Temp("alien.json"), AlienJson);

        var loader = new ProfileLoader();
        var profile = loader.LoadOrDefault(Temp("alien.json"));

        Assert.Null(loader.LastError);
        Assert.Equal("Alien test wire", profile.Name);
        Assert.Single(profile.Commands);
        Assert.Equal("PING", profile.Commands[0].Render(string.Empty));
    }

    // ----- validation --------------------------------------------------------

    [Fact]
    public void A_Bad_Delimiter_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with { Wire = new WireProfile { Delimiter = ":" } };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("delimiter", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void An_Unfamiliar_Field_Name_Is_A_Valid_Custom_Field()
    {
        // Names beyond the canonical sets are custom fields now: parsed, logged and
        // graphed like any other — validation only rejects unsafe shapes (see
        // CustomFieldTests), not unfamiliar names.
        var profile = LegacyMissionProfile.Create() with
        {
            Container = [new FieldBinding { Field = "bogusField", Index = 33 }],
            Payloads = [],
            Wire = new WireProfile { RequireFieldCount = 0 },
        };

        var errors = profile.Validate();

        Assert.DoesNotContain(errors, e => e.Contains("bogusField"));
    }

    [Fact]
    public void A_Field_Bound_Beyond_The_Required_Count_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Wire = new WireProfile { RequireFieldCount = 10 },
        };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("requires only 10 fields"));
    }

    [Fact]
    public void A_Duplicate_Binding_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Container =
            [
                .. LegacyMissionProfile.Create().Container,
                new FieldBinding { Field = "altitude", Index = 18 },
            ],
        };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("'altitude' is bound more than once"));
    }

    [Fact]
    public void An_Undeclared_Command_Placeholder_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Commands = [new CommandDefinition { Id = "go", Template = "GO,{team},{speed}" }],
        };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("undeclared placeholder '{speed}'"));
    }

    [Fact]
    public void An_Unsupported_Version_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with { Version = 99 };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("Unsupported profile version 99"));
    }

    [Fact]
    public void A_Limit_On_An_Unknown_Field_Is_Reported()
    {
        var profile = LegacyMissionProfile.Create() with
        {
            Limits = [new FieldLimit { Field = "rotationRate", Min = 0, Max = 10 }],
        };

        var errors = profile.Validate();

        Assert.Contains(errors, e => e.Contains("Limit field 'rotationRate'"));
    }

    // ----- file fallback -----------------------------------------------------

    [Fact]
    public void A_Missing_File_Falls_Back_To_The_Legacy_Profile_Without_An_Error()
    {
        var loader = new ProfileLoader();

        var profile = loader.LoadOrDefault(Temp("does-not-exist.json"));

        Assert.Null(loader.LastError);
        Assert.Equal(LegacyMissionProfile.Create().Name, profile.Name);
    }

    [Fact]
    public void A_Corrupt_File_Falls_Back_To_The_Legacy_Profile_With_The_Reason()
    {
        File.WriteAllText(Temp("corrupt.json"), "{ not json");

        var loader = new ProfileLoader();
        var profile = loader.LoadOrDefault(Temp("corrupt.json"));

        Assert.NotNull(loader.LastError);
        Assert.Contains("Invalid profile JSON", loader.LastError);
        Assert.Equal(LegacyMissionProfile.Create().Name, profile.Name);
    }

    [Fact]
    public void An_Invalid_Profile_Falls_Back_To_The_Legacy_Profile_With_The_Errors()
    {
        File.WriteAllText(Temp("invalid.json"), """{ "version": 1, "name": "Broken", "wire": { "delimiter": "x" } }""");

        var loader = new ProfileLoader();
        var profile = loader.LoadOrDefault(Temp("invalid.json"));

        Assert.NotNull(loader.LastError);
        Assert.Contains("delimiter", loader.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(LegacyMissionProfile.Create().Name, profile.Name);
    }

    // ----- 3D model slots ---------------------------------------------------

    [Fact]
    public void The_3D_Model_Slots_Round_Trip()
    {
        string json = """
            {
              "name": "Twin models",
              "wire": { "header": "#", "footer": "~", "delimiter": ",", "requireFieldCount": 12 },
              "containerModel": "models/shell.glb",
              "container": [ { "field": "altitude", "index": 0, "scale": 0.1 } ],
              "payloads": [
                { "name": "sp1", "model": "models/sp1.obj", "fields": [ { "field": "altitude", "index": 1 } ] },
                { "name": "sp2", "fields": [ { "field": "altitude", "index": 6 } ] }
              ]
            }
            """;

        var profile = new ProfileLoader().FromJson(json);

        Assert.NotNull(profile);
        Assert.Equal("models/shell.glb", profile!.ContainerModel);
        Assert.Equal("models/sp1.obj", profile.Payloads[0].Model);
        Assert.Null(profile.Payloads[1].Model);

        var reparsed = new ProfileLoader().FromJson(new ProfileLoader().ToJson(profile));
        Assert.Equal("models/shell.glb", reparsed!.ContainerModel);
        Assert.Equal("models/sp1.obj", reparsed.Payloads[0].Model);
    }

    [Fact]
    public void Model_Slots_Are_Opt_In_And_Never_Break_Validation()
    {
        var profile = LegacyMissionProfile.Create();

        Assert.Null(profile.ContainerModel);
        Assert.All(profile.Payloads, p => Assert.Null(p.Model));
        Assert.Empty(profile.Validate());

        // A declared path that points nowhere is not a schema error: the twin falls
        // back to its procedural meshes, and the profile stays usable on any machine.
        var withDanglingPath = profile with { ContainerModel = "models/gone.glb" };
        Assert.Empty(withDanglingPath.Validate());
    }
}
