using Gcs.Core.Health;

namespace Gcs.Tests;

public sealed class AlarmRegistryTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-10-28T12:00:00Z");

    [Fact]
    public void A_Repeat_Raises_One_History_Entry()
    {
        var registry = new AlarmRegistry();
        var changes = new List<AlarmChange>();
        registry.Changed += (_, change) => changes.Add(change);

        registry.Raise("telemetry.lost", AlarmSeverity.Danger, "TELEMETRY LOST", "No frame for 12 s", T0);
        registry.Raise("telemetry.lost", AlarmSeverity.Danger, "TELEMETRY LOST", "No frame for 12 s", T0);
        registry.Raise("telemetry.lost", AlarmSeverity.Danger, "TELEMETRY LOST", "No frame for 12 s", T0);

        Assert.Single(registry.Active);
        Assert.Single(registry.History);
        Assert.Single(changes);
        Assert.Equal(AlarmChangeKind.Raised, changes[0].Kind);
    }

    [Fact]
    public void A_Severity_Or_Message_Change_Is_A_Fresh_Alarm()
    {
        var registry = new AlarmRegistry();
        registry.Raise("telemetry.stale", AlarmSeverity.Warning, "STALE", "3 s", T0);
        registry.Raise("telemetry.stale", AlarmSeverity.Danger, "LOST", "12 s", T0.AddSeconds(9));

        Alarm active = Assert.Single(registry.Active);
        Assert.Equal(AlarmSeverity.Danger, active.Severity);
        Assert.False(active.Acknowledged);
        Assert.Equal(2, registry.History.Count);
    }

    [Fact]
    public void Acknowledge_Keeps_The_Alarm_Active_But_Not_Unacknowledged()
    {
        var registry = new AlarmRegistry();
        registry.Raise("limit.container.temperature", AlarmSeverity.Warning, "TEMP", "48 C", T0);

        registry.Acknowledge("limit.container.temperature", T0.AddSeconds(1));

        Alarm active = Assert.Single(registry.Active);
        Assert.True(active.Acknowledged);
        Assert.Equal(0, registry.UnacknowledgedCount);
        Assert.True(registry.History[0].Acknowledged);
        Assert.Null(registry.History[0].ClearedAt);
    }

    [Fact]
    public void A_New_Reading_Keeps_The_Acknowledgement_And_Adds_No_History()
    {
        var registry = new AlarmRegistry();
        var changes = new List<AlarmChange>();
        registry.Raise("limit.container.voltage", AlarmSeverity.Warning, "VOLTAGE", "Outside 3.5 to 4.3", T0, "3.4 V");
        registry.Acknowledge("limit.container.voltage", T0.AddSeconds(1));
        int history = registry.History.Count;
        registry.Changed += (_, change) => changes.Add(change);

        registry.Raise("limit.container.voltage", AlarmSeverity.Warning, "VOLTAGE", "Outside 3.5 to 4.3", T0.AddSeconds(2), "3.2 V");
        registry.Raise("limit.container.voltage", AlarmSeverity.Warning, "VOLTAGE", "Outside 3.5 to 4.3", T0.AddSeconds(3), "3.2 V");

        Alarm active = Assert.Single(registry.Active);
        Assert.True(active.Acknowledged);
        Assert.Equal("3.2 V", active.Reading);
        Assert.Equal(T0, active.RaisedAt);
        Assert.Equal(history, registry.History.Count);
        Assert.Equal(AlarmChangeKind.Refreshed, Assert.Single(changes).Kind);
    }

    [Fact]
    public void Clear_Removes_The_Alarm_And_Keeps_History()
    {
        var registry = new AlarmRegistry();
        registry.Raise("link.fault", AlarmSeverity.Danger, "LINK LOST", "cable", T0);
        registry.Clear("link.fault", T0.AddSeconds(2));

        Assert.Empty(registry.Active);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Equal(2, registry.History.Count);
        Assert.NotNull(registry.History[0].ClearedAt);
        Assert.False(registry.Contains("link.fault"));
    }

    [Fact]
    public void ClearByPrefix_Only_Touches_Matching_Keys()
    {
        var registry = new AlarmRegistry();
        registry.Raise("limit.container.temperature", AlarmSeverity.Warning, "TEMP", "48 C", T0);
        registry.Raise("limit.container.voltage", AlarmSeverity.Danger, "VOLT", "9 V", T0);
        registry.Raise("telemetry.lost", AlarmSeverity.Danger, "LOST", "12 s", T0);

        registry.ClearByPrefix("limit.", T0.AddSeconds(1));

        Alarm active = Assert.Single(registry.Active);
        Assert.Equal("telemetry.lost", active.Key);
    }

    [Fact]
    public void Active_Alarms_Are_Ordered_By_Severity_Then_Recency()
    {
        var registry = new AlarmRegistry();
        registry.Raise("info", AlarmSeverity.Info, "INFO", "a", T0);
        registry.Raise("warn-old", AlarmSeverity.Warning, "WARN", "b", T0.AddSeconds(1));
        registry.Raise("danger", AlarmSeverity.Danger, "DANGER", "c", T0.AddSeconds(2));
        registry.Raise("warn-new", AlarmSeverity.Warning, "WARN", "d", T0.AddSeconds(3));

        Assert.Equal(
            new[] { "danger", "warn-new", "warn-old", "info" },
            registry.Active.Select(alarm => alarm.Key).ToArray());
    }

    [Fact]
    public void History_Is_Bounded()
    {
        var registry = new AlarmRegistry(historyLimit: 3);

        for (int i = 0; i < 5; i++)
            registry.Raise($"alarm.{i}", AlarmSeverity.Info, "INFO", i.ToString());

        Assert.Equal(3, registry.History.Count);
        Assert.Equal("alarm.4", registry.History[0].Key);
        Assert.Equal(5, registry.Active.Count);
    }

    [Fact]
    public void Empty_Keys_Are_Ignored()
    {
        var registry = new AlarmRegistry();
        registry.Raise(" ", AlarmSeverity.Danger, "X", "Y");
        registry.Clear("");
        registry.Acknowledge(null!);

        Assert.Equal(0, registry.ActiveCount);
        Assert.Empty(registry.History);
    }
}
