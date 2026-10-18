using Gcs.Core.Models;
using Gcs.Core.Profile;

namespace Gcs.Tests;

/// <summary>
/// Dashboard limits: a profile declares min/max per field, the evaluator names every
/// reading that leaves its band so the dashboard can colour it — and stays silent
/// otherwise, so a healthy flight never lights up.
/// </summary>
public class FieldLimitTests
{
    private static TelemetryPacket Packet(
        ContainerTelemetry? container = null, params PayloadTelemetry[] payloads)
        => new()
        {
            Container = container ?? new ContainerTelemetry(),
            Payloads = payloads,
            RawLine = string.Empty,
            RawFields = Array.Empty<string>(),
        };

    [Fact]
    public void Reading_Inside_The_Band_Raises_No_Alarm()
    {
        var limits = new[]
        {
            new FieldLimit { Field = "voltage", Min = 20, Max = 30, Severity = "danger" },
        };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { Voltage = 28.52 }));

        Assert.Empty(alarms);
    }

    [Fact]
    public void Reading_Above_Max_Raises_The_Declared_Severity_With_The_Value()
    {
        var limits = new[]
        {
            new FieldLimit { Field = "temperature", Max = 29, Severity = "danger" },
        };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { Temperature = 31.9 }));

        LimitAlarm alarm = Assert.Single(alarms);
        Assert.Equal("container", alarm.Scope);
        Assert.Equal("temperature", alarm.Field);
        Assert.Equal(31.9, alarm.Value);
        Assert.Equal("danger", alarm.Severity);
    }

    [Fact]
    public void Reading_Below_Min_Raises_Warn_By_Default()
    {
        var limits = new[] { new FieldLimit { Field = "voltage", Min = 30 } };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { Voltage = 28.52 }));

        LimitAlarm alarm = Assert.Single(alarms);
        Assert.Equal("warn", alarm.Severity);
    }

    [Fact]
    public void A_Limit_Without_Bounds_Never_Fires()
    {
        var limits = new[] { new FieldLimit { Field = "voltage", Severity = "danger" } };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { Voltage = 0.01 }));

        Assert.Empty(alarms);
    }

    [Fact]
    public void Text_Fields_Are_Skipped()
    {
        var limits = new[] { new FieldLimit { Field = "missionTime", Min = 1, Max = 2 } };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { MissionTime = "15:00:10" }));

        Assert.Empty(alarms);
    }

    [Fact]
    public void Payload_Scope_Matches_Its_Block_By_Name()
    {
        var limits = new[] { new FieldLimit { Scope = "sp1", Field = "rotationRate", Max = 36, Severity = "danger" } };
        var packet = Packet(
            new ContainerTelemetry(),
            new PayloadTelemetry { Block = "sp1", RotationRate = 37 },
            new PayloadTelemetry { Block = "sp2", RotationRate = 35 });

        var alarms = FieldLimits.Evaluate(limits, packet);

        LimitAlarm alarm = Assert.Single(alarms);
        Assert.Equal("sp1", alarm.Scope);
        Assert.Equal(37, alarm.Value);
        Assert.Equal("danger", alarm.Severity);
    }

    [Fact]
    public void Scope_Matching_Is_Case_Insensitive()
    {
        var limits = new[] { new FieldLimit { Scope = "SP1", Field = "temperature", Min = 30.5 } };
        var packet = Packet(
            new ContainerTelemetry(),
            new PayloadTelemetry { Block = "sp1", Temperature = 29.7 });

        var alarms = FieldLimits.Evaluate(limits, packet);

        Assert.Single(alarms);
    }

    [Fact]
    public void An_Unknown_Scope_Is_Skipped_Instead_Of_Throwing()
    {
        var limits = new[] { new FieldLimit { Scope = "science", Field = "temperature", Min = 30.5 } };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry { Temperature = 1 }));

        Assert.Empty(alarms);
    }

    [Fact]
    public void A_Custom_Numeric_Field_Is_Evaluated()
    {
        var limits = new[] { new FieldLimit { Field = "fuelTemp", Max = 100, Severity = "danger" } };
        var container = new ContainerTelemetry
        {
            CustomFields = new[]
            {
                new CustomFieldValue { Name = "fuelTemp", IsNumeric = true, Number = 120 },
            },
        };

        var alarms = FieldLimits.Evaluate(limits, Packet(container));

        LimitAlarm alarm = Assert.Single(alarms);
        Assert.Equal(120, alarm.Value);
    }

    [Fact]
    public void Every_Breached_Limit_Reports()
    {
        var limits = new[]
        {
            new FieldLimit { Field = "voltage", Min = 30 },
            new FieldLimit { Field = "temperature", Max = 29, Severity = "danger" },
            new FieldLimit { Field = "gpsSatellites", Min = 4, Severity = "danger" },
        };

        var alarms = FieldLimits.Evaluate(limits, Packet(new ContainerTelemetry
        {
            Voltage = 28.5,
            Temperature = 30,
            GpsSatellites = 6,
        }));

        Assert.Equal(2, alarms.Count);
    }

    [Fact]
    public void An_Empty_Limit_List_Is_Silent()
    {
        Assert.Empty(FieldLimits.Evaluate(Array.Empty<FieldLimit>(), Packet()));
    }
}
