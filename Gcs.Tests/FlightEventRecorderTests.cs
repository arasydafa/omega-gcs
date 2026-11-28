using Gcs.Logging;

namespace Gcs.Tests;

public sealed class FlightEventRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));
    private DateTimeOffset _now = DateTimeOffset.Parse("2026-10-28T12:00:00Z");

    public void Dispose()
    {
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
    public void Writes_The_Station_And_Session_Logs()
    {
        string station = Path.Combine(_dir, "Events");
        string session = Path.Combine(_dir, "SESSION_1");
        using var recorder = new FlightEventRecorder(station, () => _now);

        Assert.True(recorder.StartSession(session), recorder.LastError);
        Assert.True(recorder.Write(
            FlightEventKind.Session,
            FlightEventSeverity.Info,
            "Session started",
            "SESSION_1",
            "session"));
        Assert.True(recorder.Write(
            FlightEventKind.Command,
            FlightEventSeverity.Warning,
            "Flight ON sent",
            "CMD,2722,CX,ON"));

        string[] stationFiles = Directory.GetFiles(station, "EVENTS_*.jsonl");
        Assert.Single(stationFiles);
        Assert.Equal("EVENTS_20261028.jsonl", Path.GetFileName(stationFiles[0]));

        IReadOnlyList<FlightEvent> sessionEvents =
            FlightEventRecorder.Read(Path.Combine(session, FlightEventRecorder.SessionFileName));
        Assert.Equal(2, sessionEvents.Count);
        Assert.Equal(FlightEventKind.Command, sessionEvents[1].Kind);
        Assert.Equal(FlightEventSeverity.Warning, sessionEvents[1].Severity);
        Assert.Equal("CMD,2722,CX,ON", sessionEvents[1].Detail);

        IReadOnlyList<FlightEvent> stationEvents = FlightEventRecorder.ReadLatestStation(station);
        Assert.Equal(2, stationEvents.Count);

        recorder.EndSession();
        Assert.True(recorder.Write(FlightEventKind.Link, FlightEventSeverity.Info, "Link closed"));
        Assert.Equal(3, FlightEventRecorder.ReadLatestStation(station).Count);
        Assert.Equal(2, FlightEventRecorder.Read(Path.Combine(session, FlightEventRecorder.SessionFileName)).Count);
    }

    [Fact]
    public void Rotates_The_Station_File_By_Local_Day()
    {
        string station = Path.Combine(_dir, "Events");
        using var recorder = new FlightEventRecorder(
            station,
            () => _now);

        Assert.True(recorder.Write(FlightEventKind.Note, FlightEventSeverity.Info, "First"));
        _now = _now.AddDays(1);
        Assert.True(recorder.Write(FlightEventKind.Note, FlightEventSeverity.Info, "Second"));

        string[] files = Directory.GetFiles(station, "EVENTS_*.jsonl");
        Assert.Equal(2, files.Length);
        Assert.Single(FlightEventRecorder.Read(files[0]));
        Assert.Single(FlightEventRecorder.Read(files[1]));
    }

    [Fact]
    public void A_Torn_Line_Does_Not_Hide_Valid_Events()
    {
        string path = Path.Combine(_dir, "events.jsonl");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(
            path,
            """
            {"at":"2026-10-28T12:00:00+00:00","kind":"session","severity":"info","message":"Started"}
            {"at":"2026-10-28T12:00:01+00:00","kind":
            {"at":"2026-10-28T12:00:02+00:00","kind":"link","severity":"danger","message":"Lost"}
            """);

        IReadOnlyList<FlightEvent> events = FlightEventRecorder.Read(path);

        Assert.Equal(2, events.Count);
        Assert.Equal(FlightEventKind.Session, events[0].Kind);
        Assert.Equal(FlightEventKind.Link, events[1].Kind);
        Assert.Equal(FlightEventSeverity.Danger, events[1].Severity);
    }

    [Fact]
    public void Reading_A_Missing_File_Or_Folder_Is_Empty()
    {
        Assert.Empty(FlightEventRecorder.Read(Path.Combine(_dir, "missing.jsonl")));
        Assert.Empty(FlightEventRecorder.ReadLatestStation(Path.Combine(_dir, "missing")));
        Assert.Empty(FlightEventRecorder.Read(Path.Combine(_dir, "missing.jsonl"), max: 0));
    }

    [Fact]
    public void Written_Events_Are_Observed_Even_When_The_Disk_Fails()
    {
        // A file where the log folder should be makes every write fail; the live feed
        // must still see the event so the alarm view can show it.
        string blocker = Path.Combine(_dir, "blocked");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(blocker, "not a folder");

        using var recorder = new FlightEventRecorder(blocker, () => _now);
        var seen = new List<FlightEvent>();
        recorder.Written += (_, entry) => seen.Add(entry);

        Assert.False(recorder.Write(FlightEventKind.Note, FlightEventSeverity.Info, "Offline"));
        FlightEvent observed = Assert.Single(seen);
        Assert.Equal("Offline", observed.Message);
        Assert.NotNull(recorder.LastError);
    }
}
