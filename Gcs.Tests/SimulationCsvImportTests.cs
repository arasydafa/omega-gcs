using Gcs.Simulation;

namespace Gcs.Tests;

/// <summary>
/// CSV import, ported from base Form1.cs: BindData (line 601) keeps row 0 as the grid
/// headers, SendCSV (line 644) skips lines containing '#', skips rows where any field is
/// the empty string, and reads the packet type from values[3]. A bad file must surface
/// LastError instead of throwing, like every other component in the port.
/// </summary>
[Collection("Simulation")]
public class SimulationCsvImportTests : SimulationTestBase
{
    [Fact]
    public void Import_Keeps_The_Header_Row_Separately_From_The_Data_Rows()
    {
        string path = WriteCsv("frames.csv", CsvHeader, TestData.InoLine8, TestData.InoLine10);
        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);

        Assert.Null(source.LastError);
        Assert.Equal(path, source.FilePath);
        Assert.Equal(CsvHeader.Split(','), source.ColumnNames);
        Assert.Equal(2, source.Rows.Count);
        Assert.Equal(TestData.InoLine8, source.Rows[0].RawLine);
        Assert.Equal(TestData.InoLine10, source.Rows[1].RawLine);
        Assert.Equal(0, source.CommentRowsSkipped);
        Assert.Equal(0, source.IncompleteRowsSkipped);
    }

    [Fact]
    public void Import_Skips_Rows_Containing_A_Sharp()
    {
        string path = WriteCsv(
            "comments.csv",
            CsvHeader,
            "# comment written by the ground crew",
            TestData.InoLine8,
            "#2722,15:00:11,0101,C,F,N,N,375", // even an enveloped frame is dropped: legacy SendCSV only tests Contains('#')
            TestData.InoLine10);

        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);
        Assert.Equal(new[] { TestData.InoLine8, TestData.InoLine10 }, source.Rows.Select(row => row.RawLine));
        Assert.Equal(2, source.CommentRowsSkipped);
        Assert.Equal(0, source.IncompleteRowsSkipped);
    }

    [Fact]
    public void Import_Skips_Rows_With_An_Empty_Field()
    {
        string path = WriteCsv(
            "gaps.csv",
            CsvHeader,
            TestData.InoLine8,
            TestData.WithField(TestData.InoLine8, 2, ""), // gap in the middle of the row
            string.Empty,                                  // blank line
            TestData.InoLine8 + ",",                       // trailing comma
            TestData.InoLine10);

        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);
        Assert.Equal(new[] { TestData.InoLine8, TestData.InoLine10 }, source.Rows.Select(row => row.RawLine));
        Assert.Equal(3, source.IncompleteRowsSkipped);
        Assert.Equal(0, source.CommentRowsSkipped);
    }

    [Fact]
    public void Import_Keeps_The_Packet_Type_Column_The_Legacy_Replay_Used()
    {
        string second = TestData.WithField(TestData.InoLine10, 3, "H");
        string path = WriteCsv("types.csv", CsvHeader, TestData.InoLine8, second);

        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);
        Assert.Equal("C", source.Rows[0].PacketType); // legacy values[3], collected into Col4
        Assert.Equal("C", source.Rows[0][3]);
        Assert.Equal("H", source.Rows[1].PacketType);
    }

    [Fact]
    public void Import_Of_A_Malformed_Row_Surfaces_LastError_Without_Throwing()
    {
        // Three fields and no empty one: it passes both skip rules but has no values[3],
        // which aborted the whole import in the legacy SendCSV try block.
        string path = WriteCsv("short.csv", CsvHeader, TestData.InoLine8, "2722,15:00:10,0100");
        var source = new CsvTelemetrySource();

        bool loaded = source.Load(path); // must not throw

        Assert.False(loaded);
        Assert.NotNull(source.LastError);
        Assert.Contains("packet-type", source.LastError!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(source.Rows); // a failed load leaves no partial state behind
        Assert.Empty(source.ColumnNames);
        Assert.Null(source.FilePath);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Import_Of_A_Missing_Path_Surfaces_LastError_Without_Throwing(string? path)
    {
        var source = new CsvTelemetrySource();

        Assert.False(source.Load(path));
        Assert.NotNull(source.LastError);
        Assert.Empty(source.Rows);
        Assert.Empty(source.ColumnNames);
    }

    [Fact]
    public void Import_Of_A_Nonexistent_File_Surfaces_LastError_Without_Throwing()
    {
        var source = new CsvTelemetrySource();

        Assert.False(source.Load(Path.Combine(Dir, "does-not-exist.csv")));
        Assert.NotNull(source.LastError);
        Assert.Empty(source.Rows);
    }

    [Fact]
    public void Import_Of_An_Empty_File_Surfaces_LastError_Without_Throwing()
    {
        Directory.CreateDirectory(Dir);
        string path = Path.Combine(Dir, "empty.csv");
        File.WriteAllBytes(path, Array.Empty<byte>());

        var source = new CsvTelemetrySource();

        Assert.False(source.Load(path));
        Assert.NotNull(source.LastError);
        Assert.Empty(source.ColumnNames);
        Assert.Empty(source.Rows);
    }

    [Fact]
    public void Import_Of_A_Header_Only_File_Succeeds_With_No_Rows()
    {
        string path = WriteCsv("header-only.csv", CsvHeader);
        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);
        Assert.Equal(CsvHeader.Split(','), source.ColumnNames);
        Assert.Empty(source.Rows);
        Assert.Null(source.LastError);
    }

    [Fact]
    public void Import_Of_The_Legacy_Flight_Log_Keeps_The_Rows_With_Their_Trailing_Comma()
    {
        // The GUI's own FLIGHT_2722_C.csv rows end with "SP2XON,". The legacy
        // !values.Any(s => s == "") rule in SendCSV dropped every single one of them;
        // with the header detected as a container flight log, the trailing comma (and
        // any empty pad cell) is now part of the format instead of a defect.
        string path = WriteCsv(
            "flight-log.csv",
            CsvHeader,
            "2722,15:00:16,106,C,F,N,N,350,29.5,1.06,03:00:16,-7.2802,112.7831,62.8,6,SP2Release,51,26,SP2XON,");

        var source = new CsvTelemetrySource();

        Assert.True(source.Load(path), source.LastError);
        Assert.Single(source.Rows);
        Assert.Equal(CsvFileLayout.ContainerLog, source.Layout);
        Assert.Equal(0, source.IncompleteRowsSkipped);
        Assert.Equal("C", source.Rows[0].PacketType);
    }

    [Fact]
    public void Clear_Drops_Everything_Loaded()
    {
        string path = WriteCsv("clear.csv", CsvHeader, TestData.InoLine8);
        var source = new CsvTelemetrySource();
        Assert.True(source.Load(path), source.LastError);

        source.Clear();

        Assert.Null(source.FilePath);
        Assert.Null(source.LastError);
        Assert.Empty(source.ColumnNames);
        Assert.Empty(source.Rows);
    }
}
