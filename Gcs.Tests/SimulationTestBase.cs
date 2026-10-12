using Gcs.Simulation;

namespace Gcs.Tests;

/// <summary>
/// Shared fixtures for the simulation tests: every CSV is written under
/// <c>%TEMP%\gcs-simulation-tests\&lt;guid&gt;</c> and deleted again on dispose, so the
/// suite never writes outside the temp directory.
/// </summary>
public abstract class SimulationTestBase : IDisposable
{
    /// <summary>
    /// Header row of the legacy flight logs (base repo bin\Debug\LogDataFile\FLIGHT_2722_C.csv),
    /// without the line break the logger appends.
    /// </summary>
    protected const string CsvHeader =
        "Team ID, Mission Time, Packet Count, Packet Type, Mode, SP1 Released, SP2 Released, Altitude, Temperature, " +
        "Voltage, GPS Time, GPS Latitude, GPS Longitude, GPS Altitude, GPS Satellites, " +
        "Software State, SP1 Packet Count, SP2 Packet Count, CMD Echo ";

    protected readonly string Dir =
        Path.Combine(Path.GetTempPath(), "gcs-simulation-tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(Dir, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }

        GC.SuppressFinalize(this);
    }

    /// <summary>Writes <paramref name="lines"/> to a fresh file under the test's temp directory.</summary>
    protected string WriteCsv(string name, params string[] lines)
    {
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, name);
        File.WriteAllLines(path, lines);
        return path;
    }

    /// <summary>Builds a row without touching the file system.</summary>
    protected static CsvRow Row(string line) => new(line, line.Split(','));

    /// <summary>Writes a header + <paramref name="dataRows"/> CSV and loads it end to end.</summary>
    protected ReplayEngine CreateEngine(params string[] dataRows)
    {
        string[] lines = new string[dataRows.Length + 1];
        lines[0] = CsvHeader;
        Array.Copy(dataRows, 0, lines, 1, dataRows.Length);

        var source = new CsvTelemetrySource();
        Assert.True(source.Load(WriteCsv("frames.csv", lines)), source.LastError);

        var engine = new ReplayEngine();
        Assert.True(engine.Load(source), engine.LastError);
        return engine;
    }
}
