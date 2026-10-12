namespace Gcs.Logging;

/// <summary>The three CSV streams the GCS writes, matching the base GUI's log switches.</summary>
public enum CsvLogKind
{
    /// <summary>FLIGHT_&lt;team&gt;_C.csv — the container frame.</summary>
    Container,

    /// <summary>FLIGHT_&lt;team&gt;_SP1.csv — payload 1 frame.</summary>
    Payload1,

    /// <summary>FLIGHT_&lt;team&gt;_SP2.csv — payload 2 frame.</summary>
    Payload2,
}
