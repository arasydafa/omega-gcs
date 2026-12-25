using Gcs.Core.Models;
using Gcs.Logging;

namespace Gcs.Tests;

public sealed class FlightCsvTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "gcs-flight-csv-" + Guid.NewGuid().ToString("N"));

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static ContainerTelemetry Row(int count) => new() { TeamId = 7, PacketCount = count };

    private string[] Lines(params string[] parts)
        => File.ReadAllText(Path.Combine(new[] { _root }.Concat(parts).ToArray()))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void Two_Flights_Share_No_Rows_And_Each_Has_One_Header()
    {
        Directory.CreateDirectory(_root);
        using var logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = _root, TeamId = 7 });
        Assert.True(logger.Start(CsvLogKind.Container));

        foreach ((string flight, int count) in new[] { ("one", 1), ("two", 2) })
        {
            Assert.True(logger.MoveTo(Path.Combine(_root, flight)), logger.LastError);
            logger.WriteContainer(Row(count));
            Assert.True(logger.MoveTo(_root), logger.LastError);
        }

        logger.WriteContainer(Row(3));
        logger.Dispose();

        foreach ((string flight, string count) in new[] { ("one", ", 1,"), ("two", ", 2,") })
        {
            string[] lines = Lines(flight, "FLIGHT_7_C.csv");
            Assert.Equal(2, lines.Length);
            Assert.StartsWith("Team ID", lines[0]);
        }

        Assert.StartsWith("7,,2,", Lines("two", "FLIGHT_7_C.csv")[1]);
        Assert.StartsWith("7,,3,", Lines("FLIGHT_7_C.csv")[^1]);
    }

    [Fact]
    public void A_Folder_That_Cannot_Be_Written_Keeps_Logging_Where_It_Was()
    {
        Directory.CreateDirectory(_root);
        string blocked = Path.Combine(_root, "blocked");
        File.WriteAllText(blocked, "a file, not a folder");
        using var logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = _root, TeamId = 7 });
        Assert.True(logger.Start(CsvLogKind.Container));

        Assert.False(logger.MoveTo(blocked));
        logger.WriteContainer(Row(5));
        logger.Dispose();

        Assert.StartsWith("7,,5,", Lines("FLIGHT_7_C.csv")[^1]);
    }

    [Fact]
    public void Export_Copies_The_Flight_And_Never_Replaces_Without_Being_Told()
    {
        string session = Path.Combine(_root, "session");
        string usb = Path.Combine(_root, "usb");
        Directory.CreateDirectory(Path.Combine(session, FlightCsvExport.FolderName));
        Directory.CreateDirectory(usb);
        File.WriteAllText(Path.Combine(session, FlightCsvExport.FolderName, "Flight_7C.csv"), "new");
        File.WriteAllText(Path.Combine(usb, "Flight_7C.csv"), "old");

        Assert.Equal(new[] { "Flight_7C.csv" }, FlightCsvExport.Conflicts(session, usb));
        Assert.Throws<IOException>(() => FlightCsvExport.Copy(session, usb, overwrite: false));
        Assert.Equal("old", File.ReadAllText(Path.Combine(usb, "Flight_7C.csv")));
        Assert.Equal(1, FlightCsvExport.Copy(session, usb, overwrite: true));
        Assert.Equal("new", File.ReadAllText(Path.Combine(usb, "Flight_7C.csv")));
    }
}
