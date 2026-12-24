namespace Gcs.Simulation;

/// <summary>What the station does with one replayed row.</summary>
public enum UplinkDecision
{
    /// <summary>No link: the row is only replayed on the station.</summary>
    Local,

    /// <summary>Write the SIMP command to the link.</summary>
    Send,

    /// <summary>The row has no pressure value; nothing is written.</summary>
    Skip,

    /// <summary>A link is up but the operator has not approved transmitting: pause.</summary>
    Hold,
}

/// <summary>
/// The operator's approval to transmit a replay. It is given for the link that is up at
/// the time and is lost when that link goes away, so a replay can never start
/// transmitting on its own when a link connects or reconnects.
/// </summary>
public sealed class SimulationUplinkGate
{
    private int _armed;

    public bool IsArmed => Volatile.Read(ref _armed) == 1;

    public void Arm() => Volatile.Write(ref _armed, 1);

    public void Disarm() => Volatile.Write(ref _armed, 0);

    public UplinkDecision Decide(bool linkConnected, bool transmittable)
    {
        if (!linkConnected)
        {
            Disarm();
            return UplinkDecision.Local;
        }

        if (!IsArmed)
            return UplinkDecision.Hold;

        return transmittable ? UplinkDecision.Send : UplinkDecision.Skip;
    }
}
