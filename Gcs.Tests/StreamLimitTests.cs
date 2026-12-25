using Gcs.Core.Parsing;
using Gcs.Core.Profile;

namespace Gcs.Tests;

public class StreamLimitTests
{
    private static readonly MissionProfile Mission = new()
    {
        Name = "limits",
        Wire = new WireProfile { RequireFieldCount = 0, LegacyLengthGate = false, Header = "", Footer = "" },
        Streams =
        [
            new StreamDefinition
            {
                Name = "probe",
                Fields =
                [
                    new StreamField { Name = "BATT", Index = 0, Type = "double" },
                    new StreamField { Name = "NOTE", Index = 1 },
                ],
            },
        ],
        Limits = [new FieldLimit { Scope = "probe", Field = "BATT", Min = 3.5, Severity = "danger" }],
    };

    private static string[] ValidationErrors(params FieldLimit[] limits)
        => (Mission with { Limits = limits }).Validate().Where(e => e.Contains("imit")).ToArray();

    [Fact]
    public void A_Stream_Column_Outside_Its_Limit_Raises_An_Alarm()
    {
        var parser = new TelemetryParser(Mission.ToParserOptions(), Mission.ToTelemetrySchema());

        LimitAlarm alarm = Assert.Single(FieldLimits.Evaluate(Mission.Limits, parser.Parse("3.1,x").Packet!));
        Assert.Equal(("probe", "BATT", "danger"), (alarm.Scope, alarm.Field, alarm.Severity));
        Assert.Empty(FieldLimits.Evaluate(Mission.Limits, parser.Parse("3.9,x").Packet!));
        // A blank cell is no reading, not zero.
        Assert.Empty(FieldLimits.Evaluate(Mission.Limits, parser.Parse(",x").Packet!));
    }

    [Fact]
    public void A_Stream_Limit_Must_Name_A_Stream_And_A_Numeric_Column()
    {
        Assert.Empty(ValidationErrors(Mission.Limits[0]));
        Assert.Single(ValidationErrors(new FieldLimit { Scope = "container", Field = "BATT" }));
        Assert.Single(ValidationErrors(new FieldLimit { Scope = "probe", Field = "NOTE" }));
    }

    [Fact]
    public void The_Editor_Document_Round_Trips_And_Rejects_Misspelled_Names()
    {
        StreamsDocument document = StreamsDocument.Read(StreamsDocument.Write(Mission), out string? error)!;

        Assert.Null(error);
        Assert.Equal("BATT", Assert.Single(document.Limits).Field);
        Assert.Equal(2, Assert.Single(document.Streams).Fields.Count);
        Assert.Null(StreamsDocument.Read("{\"streams\":[{\"name\":\"a\"}],\"limit\":[]}", out error));
        Assert.NotNull(error);
    }
}
