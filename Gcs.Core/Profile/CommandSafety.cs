namespace Gcs.Core.Profile;

/// <summary>
/// Safety policy for commands whose effect is physical or destructive. These ids are
/// the stable keys the app already reacts to, so an older profile file that still says
/// "confirm": false cannot silently disable the guard. Mission-defined commands opt in
/// with <see cref="CommandDefinition.Confirm"/>.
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

    /// <summary>True when the operator must OK the exact wire line before it is sent.</summary>
    public static bool RequiresConfirmation(CommandDefinition command)
        => command.Confirm || AlwaysConfirm.Contains(command.Id);
}
