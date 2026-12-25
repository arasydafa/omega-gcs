namespace Gcs.Core.Profile;

/// <summary>
/// The built-in default profile: the reference CanSat firmware frame exactly as the
/// legacy WinForms GUI consumed it (33 comma-separated fields, header '#', footer '~',
/// team at 0, container GPS at 11/12, payloads at 19..25 and 26..32). Used whenever no
/// mission-profile file overrides it, so the app starts and behaves identically with
/// zero configuration.
/// </summary>
public static class LegacyMissionProfile
{
    public static MissionProfile Create() => new()
    {
        Name = "Legacy CanSat wire format",
        Wire = new WireProfile
        {
            Header = "#",
            Footer = "~",
            Delimiter = ",",
            RequireFieldCount = 33,
        },
        Container =
        [
            new FieldBinding { Field = "teamId", Index = 0 },
            new FieldBinding { Field = "missionTime", Index = 1 },
            new FieldBinding { Field = "packetCount", Index = 2 },
            new FieldBinding { Field = "packetType", Index = 3 },
            new FieldBinding { Field = "mode", Index = 4 },
            new FieldBinding { Field = "sp1Released", Index = 5 },
            new FieldBinding { Field = "sp2Released", Index = 6 },
            new FieldBinding { Field = "altitude", Index = 7, Unit = "m" },
            new FieldBinding { Field = "temperature", Index = 8, Unit = "C" },
            new FieldBinding { Field = "voltage", Index = 9, Unit = "V" },
            new FieldBinding { Field = "gpsTime", Index = 10 },
            new FieldBinding { Field = "latitude", Index = 11, Unit = "deg" },
            new FieldBinding { Field = "longitude", Index = 12, Unit = "deg" },
            new FieldBinding { Field = "gpsAltitude", Index = 13, Unit = "m" },
            new FieldBinding { Field = "gpsSatellites", Index = 14 },
            new FieldBinding { Field = "softwareState", Index = 15 },
            new FieldBinding { Field = "sp1PacketCount", Index = 16 },
            new FieldBinding { Field = "sp2PacketCount", Index = 17 },
            new FieldBinding { Field = "cmdEcho", Index = 18 },
        ],
        Payloads =
        [
            new PayloadBinding
            {
                Name = "sp1",
                Fields =
                [
                    new FieldBinding { Field = "teamId", Index = 19 },
                    new FieldBinding { Field = "missionTime", Index = 20 },
                    new FieldBinding { Field = "packetCount", Index = 21 },
                    new FieldBinding { Field = "packetType", Index = 22 },
                    new FieldBinding { Field = "altitude", Index = 23, Unit = "m" },
                    new FieldBinding { Field = "temperature", Index = 24, Unit = "C" },
                    new FieldBinding { Field = "rotationRate", Index = 25, Unit = "deg/s" },
                ],
            },
            new PayloadBinding
            {
                Name = "sp2",
                Fields =
                [
                    new FieldBinding { Field = "teamId", Index = 26 },
                    new FieldBinding { Field = "missionTime", Index = 27 },
                    new FieldBinding { Field = "packetCount", Index = 28 },
                    new FieldBinding { Field = "packetType", Index = 29 },
                    new FieldBinding { Field = "altitude", Index = 30, Unit = "m" },
                    new FieldBinding { Field = "temperature", Index = 31, Unit = "C" },
                    new FieldBinding { Field = "rotationRate", Index = 32, Unit = "deg/s" },
                ],
            },
        ],
        Commands = Commands(),
        Limits = [],
    };

    /// <summary>
    /// The legacy command set (Form1.cs command table): everything is sent five times
    /// except the ST time stamp, which the base GUI sent once.
    /// </summary>
    public static IReadOnlyList<CommandDefinition> Commands() =>
    [
        new CommandDefinition { Id = "flightOn", Label = "Flight ON", Template = "CMD,{team},CX,ON", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "flightOff", Label = "Flight OFF", Template = "CMD,{team},CX,OFF", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "sp1xOn", Label = "SP1 Release ON", Template = "CMD,{team},SP1X,ON", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "sp1xOff", Label = "SP1 Release OFF", Template = "CMD,{team},SP1X,OFF", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "sp2xOn", Label = "SP2 Release ON", Template = "CMD,{team},SP2X,ON", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "sp2xOff", Label = "SP2 Release OFF", Template = "CMD,{team},SP2X,OFF", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "simEnable", Label = "SIM ENABLE", Template = "CMD,{team},SIM,ENABLE", SendCount = 5, Confirm = false },
        new CommandDefinition { Id = "simActivate", Label = "SIM ACTIVATE", Template = "CMD,{team},SIM,ACTIVATE", SendCount = 5, Confirm = false },
        new CommandDefinition { Id = "simDisable", Label = "SIM DISABLE", Template = "CMD,{team},SIM,DISABLE", SendCount = 5, Confirm = false },
        new CommandDefinition
        {
            Id = "setTime",
            Confirm = false,
            Label = "Set mission time",
            Template = "CMD,{team},ST,{time}",
            SendCount = 1,
            Parameters = [new CommandParameter { Name = "time", Label = "UTC time (HH:mm:ss)" }],
        },
        new CommandDefinition { Id = "reset", Label = "Reset counters", Template = "CMD,{team},CR,RESET", SendCount = 5, Confirm = true },
        new CommandDefinition { Id = "testOn", Label = "Test ON", Template = "CMD,{team},TES,ON", SendCount = 5, Confirm = false },
        new CommandDefinition { Id = "testOff", Label = "Test OFF", Template = "CMD,{team},TES,OFF", SendCount = 5, Confirm = false },
    ];
}
