using Gcs.Core.Commands;
using Gcs.Core.Models;

namespace Gcs.Tests;

public sealed class CommandLedgerTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-05T12:00:00Z");

    [Fact]
    public void A_Matching_Cmd_Echo_Confirms_The_Command()
    {
        var ledger = new CommandLedger();
        CommandLedgerEntry entry = ledger.RecordSent(
            "SIM ENABLE", "#CMD,2722,SIM,ENABLE~", 5, baselinePacketCount: 10, T0);

        ledger.Observe(Container(cmdEcho: "SIMENABLE", packetCount: 11, mode: "F"), T0.AddSeconds(1));

        CommandLedgerEntry resolved = Assert.Single(ledger.Entries);
        Assert.Equal(CommandOutcomeState.Confirmed, resolved.State);
        Assert.Equal("telemetry CMD echo", resolved.Evidence);
        Assert.NotNull(resolved.ResolvedAt);
        Assert.Equal(entry.Id, resolved.Id);
    }

    [Fact]
    public void A_Mode_Change_Confirms_A_Sim_Command_Without_Echo()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("SIM ACTIVATE", "CMD,2722,SIM,ACTIVATE", 5, 10, T0);

        ledger.Observe(Container(cmdEcho: "", packetCount: 11, mode: "S"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Confirmed, Assert.Single(ledger.Entries).State);
        Assert.Equal("telemetry mode S", Assert.Single(ledger.Entries).Evidence);
    }

    [Fact]
    public void A_Reset_Is_Confirmed_Although_It_Restarts_The_Counter()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Reset counters", "CMD,2722,CR,RESET", 5, baselinePacketCount: 500, T0);

        ledger.Observe(Container(cmdEcho: "CRRESET", packetCount: 1, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Confirmed, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Stale_Echo_Before_The_Baseline_Does_Not_Confirm()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Flight ON", "CMD,2722,CX,ON", 5, baselinePacketCount: 10, T0);

        ledger.Observe(Container(cmdEcho: "CXON", packetCount: 10, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Pending, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Persistent_Baseline_Echo_Does_Not_Confirm_A_Repeat()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent(
            "Flight ON",
            "CMD,2722,CX,ON",
            5,
            baselinePacketCount: 10,
            T0,
            baselineEcho: "CXON",
            baselineMode: "F");

        ledger.Observe(Container(cmdEcho: "CXON", packetCount: 11, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Pending, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Short_Echo_Does_Not_Match_Every_Command()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Flight ON", "CMD,2722,CX,ON", 5, 0, T0);

        ledger.Observe(Container(cmdEcho: "ON", packetCount: 1, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Pending, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Full_Firmware_Echo_Ending_In_The_Command_Tail_Confirms()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Flight ON", "CMD,2722,CX,ON", 5, 0, T0);

        ledger.Observe(Container(cmdEcho: "CMD2722CXON", packetCount: 1, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Confirmed, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Persistent_Baseline_Mode_Does_Not_Confirm_A_Sim_Command()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent(
            "SIM ACTIVATE",
            "CMD,2722,SIM,ACTIVATE",
            5,
            10,
            T0,
            baselineEcho: string.Empty,
            baselineMode: "S");

        ledger.Observe(Container(cmdEcho: string.Empty, packetCount: 11, mode: "S"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Pending, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void Pending_Expires_As_Unconfirmed()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Test ON", "CMD,2722,TES,ON", 5, 0, T0);

        ledger.Sweep(T0.AddSeconds(4));
        Assert.Equal(CommandOutcomeState.Pending, Assert.Single(ledger.Entries).State);

        ledger.Sweep(T0.AddSeconds(6));
        Assert.Equal(CommandOutcomeState.Unconfirmed, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void A_Write_Failure_Is_Recorded_Immediately()
    {
        var ledger = new CommandLedger();
        ledger.RecordWriteFailure("Reset counters", "CMD,2722,CR,RESET", 5, 0, T0);

        CommandLedgerEntry entry = Assert.Single(ledger.Entries);
        Assert.Equal(CommandOutcomeState.WriteFailed, entry.State);
        Assert.Equal(T0, entry.ResolvedAt);
    }

    [Fact]
    public void A_Team_Less_Command_Still_Matches()
    {
        var ledger = new CommandLedger();
        ledger.RecordSent("Flight ON", "#CMD,CX,ON~", 5, 0, T0);

        ledger.Observe(Container(cmdEcho: "CXON", packetCount: 1, mode: "F"), T0.AddSeconds(1));

        Assert.Equal(CommandOutcomeState.Confirmed, Assert.Single(ledger.Entries).State);
    }

    [Fact]
    public void The_Ledger_Is_Bounded_Newest_First()
    {
        var ledger = new CommandLedger();
        for (int i = 0; i < CommandLedger.MaxEntries + 5; i++)
            ledger.RecordSent($"Command {i}", "CMD,2722,TES,ON", 1, 0, T0);

        Assert.Equal(CommandLedger.MaxEntries, ledger.Entries.Count);
        Assert.Equal($"Command {CommandLedger.MaxEntries + 4}", ledger.Entries[0].Label);
    }

    private static ContainerTelemetry Container(string cmdEcho, int packetCount, string mode)
        => new()
        {
            CmdEcho = cmdEcho,
            PacketCount = packetCount,
            Mode = mode,
        };
}
