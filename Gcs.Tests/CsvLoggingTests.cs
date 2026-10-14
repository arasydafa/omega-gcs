using System.Globalization;
using System.Text;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Logging;

namespace Gcs.Tests;

/// <summary>
/// CSV output must stay byte-compatible with the legacy GUI's three flight logs.
/// </summary>
public class CsvLoggingTests : IDisposable
{
    private const string SampleLine =
        "2722,15:00:10,0100,C,F,N,N,380,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6," +
        "SP2Release,0045,0020,SP2XON,2722,15:00:10,45,SP1,435,29.7,37," +
        "2722,15:00:10,20,SP2,400,30,35";

    private static readonly Encoding Cp1252 = Gcs.Logging.Cp1252.Instance;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));
    private readonly TelemetryCsvLogger _logger;

    public CsvLoggingTests()
        => _logger = new TelemetryCsvLogger(new CsvLogOptions { Directory = _dir, TeamId = 2722 });

    public void Dispose()
    {
        _logger.Dispose();
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch
        {
            // Temp files are best-effort.
        }
    }

    [Fact]
    public void File_Names_Match_The_Base_GUI()
    {
        Assert.Equal("FLIGHT_2722_C.csv", _logger.Options.FileName(CsvLogKind.Container));
        Assert.Equal("FLIGHT_2722_SP1.csv", _logger.Options.FileName(CsvLogKind.Payload(0)));
        Assert.Equal("FLIGHT_2722_SP2.csv", _logger.Options.FileName(CsvLogKind.Payload(1)));
    }

    [Fact]
    public void Start_Writes_The_Exact_Legacy_Headers()
    {
        _logger.StartAll();

        Assert.Equal(TelemetryCsvLogger.ContainerHeader, Read(CsvLogKind.Container));
        Assert.Equal(TelemetryCsvLogger.PayloadHeader, Read(CsvLogKind.Payload(0)));
        Assert.Equal(TelemetryCsvLogger.PayloadHeader, Read(CsvLogKind.Payload(1)));
    }

    [Fact]
    public void Container_Row_Uses_The_Legacy_Trailing_Comma_Layout()
    {
        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);

        string expected =
            "2722,15:00:10,100,C,F,N,N,380,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6," +
            "SP2Release,45,20,SP2XON,\n";

        Assert.Equal(TelemetryCsvLogger.ContainerHeader + expected, Read(CsvLogKind.Container));
        Assert.Equal(1, _logger.RowsWritten(CsvLogKind.Container));
    }

    [Fact]
    public void Payload_Rows_Use_The_Legacy_Layout()
    {
        _logger.StartAll();
        _logger.Write(Parse(SampleLine));

        Assert.Equal(
            TelemetryCsvLogger.PayloadHeader + "2722,15:00:10,45,SP1,435,29.7,37,\n",
            Read(CsvLogKind.Payload(0)));
        Assert.Equal(
            TelemetryCsvLogger.PayloadHeader + "2722,15:00:10,20,SP2,400,30,35,\n",
            Read(CsvLogKind.Payload(1)));
    }

    [Fact]
    public void Numbers_Are_Written_With_The_Invariant_Culture()
    {
        // The base GUI used the current culture: on a tr-TR machine "29.5" would land in
        // the file as "29,5" and split into an extra column on re-import.
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
            _logger.Start(CsvLogKind.Container);
            _logger.WriteContainer(Parse(SampleLine).Container);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }

        Assert.Contains("29.5,1.06", Read(CsvLogKind.Container), StringComparison.Ordinal);
        Assert.DoesNotContain("29,5", Read(CsvLogKind.Container), StringComparison.Ordinal);
    }

    [Fact]
    public void Streams_That_Were_Never_Started_Write_Nothing()
    {
        _logger.Start(CsvLogKind.Container);
        _logger.Write(Parse(SampleLine));

        Assert.False(_logger.IsEnabled(CsvLogKind.Payload(0)));
        Assert.False(_logger.IsEnabled(CsvLogKind.Payload(1)));
        Assert.Equal(0, _logger.RowsWritten(CsvLogKind.Payload(0)));
        Assert.False(File.Exists(_logger.FilePath(CsvLogKind.Payload(0))));
        Assert.True(_logger.IsEnabled(CsvLogKind.Container));
    }

    [Fact]
    public void Stopping_And_Restarting_Appends_Another_Header_And_Resets_The_Counter()
    {
        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);
        Assert.Equal(1, _logger.RowsWritten(CsvLogKind.Container));

        Assert.True(_logger.Stop(CsvLogKind.Container));
        Assert.False(_logger.IsEnabled(CsvLogKind.Container));

        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);

        string row = Read(CsvLogKind.Container);
        Assert.Equal(2, CountOccurrences(row, "Team ID, Mission Time"));
        Assert.Equal(1, _logger.RowsWritten(CsvLogKind.Container)); // counter reset on start
    }

    [Fact]
    public void Writes_Are_Appended_Not_Truncated()
    {
        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);
        _logger.Stop(CsvLogKind.Container);

        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);

        Assert.Equal(2, CountOccurrences(Read(CsvLogKind.Container), "SP2XON"));
    }

    [Fact]
    public void The_File_Is_Written_As_Windows_1252_Like_The_Base_GUI()
    {
        _logger.Start(CsvLogKind.Container);
        _logger.WriteContainer(Parse(SampleLine).Container);

        byte[] bytes = ReadBytes(CsvLogKind.Container);
        Assert.StartsWith(TelemetryCsvLogger.ContainerHeader, Cp1252.GetString(bytes), StringComparison.Ordinal);

        // UTF-8 would encode the same ASCII text identically, so prove the writer is not
        // defaulting to UTF-8 with a BOM (0xEF 0xBB 0xBF), which older tools choke on.
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
    }

    private static TelemetryPacket Parse(string line)
    {
        var result = new TelemetryParser().Parse(line);
        Assert.True(result.Success, result.Message);
        return result.Packet!;
    }

    /// <summary>Reads the log while the logger still holds it open (FileShare.ReadWrite),
    /// the same way the base GUI read its own flight logs back for MQTT publishing.</summary>
    private string Read(CsvLogKind kind) => Cp1252.GetString(ReadBytes(kind));

    private byte[] ReadBytes(CsvLogKind kind)
    {
        using var stream = new FileStream(_logger.FilePath(kind), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        int count = 0;
        for (int index = haystack.IndexOf(needle, StringComparison.Ordinal);
             index >= 0;
             index = haystack.IndexOf(needle, index + needle.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    [Fact]
    public void Without_A_Team_All_Three_Logs_Share_The_Session_Stamp()
    {
        var options = new CsvLogOptions
        {
            Directory = _dir,
            TeamId = null,
            SessionId = "20261009_213000",
        };

        Assert.Equal("FLIGHT_20261009_213000_C.csv", options.FileName(CsvLogKind.Container));
        Assert.Equal("FLIGHT_20261009_213000_SP1.csv", options.FileName(CsvLogKind.Payload(0)));
        Assert.Equal("FLIGHT_20261009_213000_SP2.csv", options.FileName(CsvLogKind.Payload(1)));
    }

    [Fact]
    public void The_Default_Session_Stamp_Is_Stable_Across_Calls()
    {
        var options = new CsvLogOptions { Directory = _dir, TeamId = null };

        var first = options.FileName(CsvLogKind.Container);
        var second = options.FileName(CsvLogKind.Container);

        Assert.Equal(first, second);
        Assert.Matches(@"^FLIGHT_\d{8}_\d{6}_C\.csv$", first);
    }
}
