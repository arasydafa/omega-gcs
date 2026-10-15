namespace Gcs.Simulation;

/// <summary>
/// Which file shape an imported CSV has, decided from its header row plus the first
/// data row (the header alone is not enough: the GUI's own flight-log header sits on
/// top of bare frames in generated files).
/// </summary>
public enum CsvFileLayout
{
    /// <summary>
    /// Not a flight-log header: every data row is a bare wire frame, exactly like the
    /// legacy firmware exports (packet type at column 3, rows with empty cells dropped).
    /// </summary>
    BareFrames,

    /// <summary>
    /// Header of FLIGHT_*_C.csv: rows carry the container columns (canonical logger
    /// columns plus the profile's custom container columns).
    /// </summary>
    ContainerLog,

    /// <summary>
    /// Header of FLIGHT_*_SPn.csv: rows carry one payload block's columns.
    /// </summary>
    PayloadLog,
}
