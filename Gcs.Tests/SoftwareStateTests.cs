using Gcs.Core.Profile;

namespace Gcs.Tests;

/// <summary>
/// The mission profile's software-state catalog: operator labels, severity colours,
/// validation, JSON round-trip, and the fallback that keeps an undeclared state
/// visible in the alert colour instead of blending in.
/// </summary>
public class SoftwareStateTests
{
    private static MissionProfile Catalog(params StateDefinition[] states) => new()
    {
        Name = "State catalog wire",
        Container = [new FieldBinding { Field = "missionTime", Index = 0 }],
        States = states,
    };

    [Fact]
    public void A_Declared_State_Overrides_Label_And_Severity()
    {
        var profile = Catalog(
            new StateDefinition { Value = "LANDED", Label = "Touchdown", Severity = "success" },
            new StateDefinition { Value = "DESCENT", Label = "Coming Down", Severity = "warn" });

        Assert.Empty(profile.Validate());

        Assert.Equal(("Touchdown", "success"), profile.ResolveState("LANDED"));
        Assert.Equal(("Coming Down", "warn"), profile.ResolveState("DESCENT"));
    }

    [Fact]
    public void State_Matching_Ignores_Case_And_Surrounding_Whitespace()
    {
        var profile = Catalog(
            new StateDefinition { Value = "LANDED", Label = "Touchdown", Severity = "success" });

        Assert.Equal(("Touchdown", "success"), profile.ResolveState("landed"));
        Assert.Equal(("Touchdown", "success"), profile.ResolveState("  Landed  "));
    }

    [Fact]
    public void An_Undeclared_State_Falls_Back_To_The_Raw_Value_And_The_Alert_Colour()
    {
        var profile = Catalog();

        Assert.Equal(("SP2Release", StateDefinition.AlertSeverity), profile.ResolveState("SP2Release"));
        Assert.Equal((string.Empty, StateDefinition.AlertSeverity), profile.ResolveState(null));
        Assert.Equal((string.Empty, StateDefinition.AlertSeverity), profile.ResolveState("   "));
    }

    [Fact]
    public void An_Empty_Label_Keeps_The_Raw_Wire_Value()
    {
        var profile = Catalog(new StateDefinition { Value = "BOOT", Severity = "info" });

        Assert.Equal(("BOOT", "info"), profile.ResolveState("BOOT"));
    }

    [Fact]
    public void A_State_Without_A_Severity_Defaults_To_Info()
    {
        var profile = Catalog(new StateDefinition { Value = "ASCENT", Label = "Going Up" });

        Assert.Empty(profile.Validate());
        Assert.Equal(("Going Up", "info"), profile.ResolveState("ASCENT"));
    }

    [Fact]
    public void Duplicate_And_Empty_State_Values_Are_Reported()
    {
        // Duplicate detection ignores case, exactly like the resolver.
        var duplicate = Catalog(
            new StateDefinition { Value = "LANDED" },
            new StateDefinition { Value = "landed" });
        var empty = Catalog(new StateDefinition { Value = "  " });

        Assert.Contains(duplicate.Validate(), e => e.Contains("declared more than once"));
        Assert.Contains(empty.Validate(), e => e.Contains("empty value"));
    }

    [Fact]
    public void An_Unknown_Severity_Is_Reported()
    {
        var profile = Catalog(new StateDefinition { Value = "LANDED", Severity = "critical" });

        Assert.Contains(profile.Validate(), e => e.Contains("unknown severity 'critical'"));
    }

    [Fact]
    public void States_Survive_A_Json_Round_Trip()
    {
        var loader = new ProfileLoader();
        var original = Catalog(
            new StateDefinition { Value = "LANDED", Label = "Touchdown", Severity = "success" },
            new StateDefinition { Value = "DESCENT", Label = "Descending", Severity = "warn" });

        var reloaded = loader.FromJson(loader.ToJson(original));

        Assert.NotNull(reloaded);
        Assert.Null(loader.LastError);
        Assert.Equal(
            original.States.Select(s => (s.Value, s.Label, s.Severity)),
            reloaded!.States.Select(s => (s.Value, s.Label, s.Severity)));
        Assert.Equal(("Touchdown", "success"), reloaded.ResolveState("LANDED"));
    }

    [Fact]
    public void The_Legacy_Profile_Declares_No_States_And_Stays_Valid()
    {
        // No catalog = today's behaviour: every state renders in the alert colour.
        var profile = LegacyMissionProfile.Create();

        Assert.Empty(profile.States);
        Assert.Empty(profile.Validate());
        Assert.Equal(("SP2Release", StateDefinition.AlertSeverity), profile.ResolveState("SP2Release"));
    }
}
