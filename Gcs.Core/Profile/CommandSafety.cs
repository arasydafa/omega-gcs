namespace Gcs.Core.Profile;

/// <summary>
/// Safety policy for commands whose effect is physical or destructive. These ids are
/// the stable keys the app already reacts to, so an older profile file that still says
/// "confirm": false cannot silently disable the guard. A mission-defined command is
/// treated as dangerous unless its profile says "confirm": false, so forgetting the
/// flag on a new FIRE or ARM command cannot make it fire on one keypress.
/// </summary>
public static class CommandSafety
{
    private static readonly HashSet<string> AlwaysConfirm = new(StringComparer.Ordinal)
    {
        "flightOn",
        "flightOff",
        "sp1xOn",
        "sp1xOff",
        "sp2xOn",
        "sp2xOff",
        "reset",
    };

    /// <summary>Built-in ids that are safe to send without asking when the flag is absent.</summary>
    private static readonly HashSet<string> Routine = new(StringComparer.Ordinal)
    {
        "simEnable",
        "simActivate",
        "simDisable",
        "setTime",
        "testOn",
        "testOff",
    };

    /// <summary>True when the operator must OK the exact wire line before it is sent.</summary>
    public static bool RequiresConfirmation(CommandDefinition command)
        => AlwaysConfirm.Contains(command.Id)
            || (command.Confirm ?? !Routine.Contains(command.Id));
}
