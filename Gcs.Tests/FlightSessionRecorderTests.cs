using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;
using Gcs.Core.Models;
using Gcs.Logging;

namespace Gcs.Tests;

public sealed class FlightSessionRecorderTests : IDisposable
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
    public void Records_Frames_Track_And_A_Completed_Manifest()
    {
        using var recorder = new FlightSessionRecorder(_dir, () => _now);
        var options = new FlightSessionOptions
        {
            Directory = _dir,
            TeamId = 2722,
            TeamName = "Range",
            ProfileName = "Demo profile",
            ProfilePath = @"C:\profiles\demo.json",
            AppVersion = "1.2.3",
            OperatorName = "operator",
        };

        Assert.True(recorder.Start(options), recorder.LastError);
        Assert.True(recorder.IsRecording);
        Assert.NotNull(recorder.CurrentDirectory);
        Assert.True(File.Exists(Path.Combine(recorder.CurrentDirectory!, FlightSessionEntry.ManifestFileName)));
        Assert.True(File.Exists(Path.Combine(recorder.CurrentDirectory!, FlightSessionEntry.TrackFileName)));

        _now = _now.AddSeconds(3);
        Assert.True(recorder.Record(Packet(-6.2000, 106.8000, altitude: 100, satellites: 8, "F", "REPLAY_OK")));
        _now = _now.AddSeconds(2);
        Assert.True(recorder.Record(Packet(-6.2010, 106.8010, altitude: 120, satellites: 10, "F", "REPLAY_OK")));
        _now = _now.AddSeconds(1);
        Assert.True(recorder.Record(Packet(0, 0, altitude: 0, satellites: 4, "S", "SIM")));

        recorder.RecordReject();
        recorder.RecordReject();

        _now = _now.AddSeconds(5);
        FlightSessionManifest? manifest = recorder.Stop();

        Assert.NotNull(manifest);
        Assert.False(recorder.IsRecording);
        Assert.Equal("completed", manifest!.Status);
        Assert.Equal(2722, manifest.TeamId);
        Assert.Equal("Range", manifest.TeamName);
        Assert.Equal("Demo profile", manifest.ProfileName);
        Assert.Equal("operator", manifest.OperatorName);
        Assert.Equal(3, manifest.Frames);
        Assert.Equal(2, manifest.Rejected);
        Assert.Equal(2, manifest.TrackPoints);
        Assert.True(manifest.DistanceMeters > 100);
        Assert.Equal(0, manifest.MinAltitude);
        Assert.Equal(120, manifest.MaxAltitude);
        Assert.Equal(4, manifest.MinSatellites);
        Assert.Equal(10, manifest.MaxSatellites);
        Assert.Equal(-6.2010, manifest.LastLatitude);
        Assert.Equal(106.8010, manifest.LastLongitude);
        Assert.Equal("S", manifest.LastMode);
        Assert.Equal("SIM", manifest.LastSoftwareState);
        Assert.NotNull(manifest.EndedAt);

        IReadOnlyList<FlightSessionEntry> sessions = FlightSessionRecorder.LoadSessions(_dir);
        FlightSessionEntry session = Assert.Single(sessions);
        Assert.Equal(manifest.Id, session.Id);
        Assert.Equal("COMPLETE", session.StatusText);
        Assert.True(session.IsComplete);
        Assert.Equal("2722 · Range", session.TeamText);
        Assert.True(File.Exists(session.TrackPath));
        Assert.True(File.Exists(session.FramesPath));

        string[] track = File.ReadAllLines(session.TrackPath);
        Assert.Equal(3, track.Length);
        Assert.Equal(FlightSessionRecorder.TrackHeader, track[0]);
        Assert.StartsWith("2026-10-28T12:00:00", track[1], StringComparison.Ordinal);
        Assert.Contains("-6.2", track[1], StringComparison.Ordinal);

        IReadOnlyList<SessionFrame> frames =
            FlightSessionRecorder.LoadFrames(session.FramesPath, out string? frameError);
        Assert.Null(frameError);
        Assert.Equal(3, frames.Count);
        Assert.Contains("-6.2", frames[0].Line, StringComparison.Ordinal);

        IReadOnlyList<SessionTrackPoint> points = FlightSessionRecorder.ReadTrack(session.TrackPath);
        Assert.Equal(2, points.Count);
        Assert.Equal(-6.2010, points[1].Latitude);
        Assert.Equal(120, points[1].Altitude);
        Assert.Equal(10, points[1].Satellites);
        Assert.Equal(12.5, points[1].Voltage);
        Assert.Equal(30.0, points[1].Temperature);
    }

    [Fact]
    public void Export_Summary_And_Gpx_Use_The_Recorded_Track()
    {
        string? summaryError = null;
        string? gpxError = null;

        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions
            {
                Directory = _dir,
                TeamId = 2722,
                ProfileName = "Demo profile",
                AppVersion = "1.2.3",
            }), recorder.LastError);

            Assert.True(recorder.Record(Packet(-6.2, 106.8, 100, 8, "F", "REPLAY_OK")));
            _now = _now.AddSeconds(1);
            Assert.True(recorder.Record(Packet(-6.201, 106.801, 120, 10, "F", "REPLAY_OK")));
            recorder.Stop();
        }

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        string summaryPath = Path.Combine(_dir, "summary.md");
        string gpxPath = Path.Combine(_dir, "track.gpx");

        Assert.True(FlightSessionRecorder.ExportSummary(session, summaryPath, out summaryError), summaryError);
        Assert.True(FlightSessionRecorder.ExportTrackGpx(session, gpxPath, out gpxError), gpxError);

        string summary = File.ReadAllText(summaryPath);
        Assert.Contains("Demo profile", summary);
        Assert.Contains("| Frames | 2 |", summary);

        XDocument gpx = XDocument.Load(gpxPath);
        XNamespace ns = "http://www.topografix.com/GPX/1/1";
        Assert.Equal(2, gpx.Descendants(ns + "trkpt").Count());
        Assert.Equal("-6.2", gpx.Descendants(ns + "trkpt").First().Attribute("lat")!.Value);
        Assert.Equal("100", gpx.Descendants(ns + "ele").First().Value);
    }

    [Fact]
    public void Invalid_Manifest_Does_Not_Hide_Valid_Sessions()
    {
        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
            Assert.True(recorder.Record(Packet(-6.2, 106.8, 100, 8, "F", "REPLAY_OK")));
            recorder.Stop();
        }

        string broken = Path.Combine(_dir, "SESSION_broken");
        Directory.CreateDirectory(broken);
        File.WriteAllText(Path.Combine(broken, FlightSessionEntry.ManifestFileName), "{not json");

        Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
    }

    [Fact]
    public void Interrupted_Session_Loads_With_A_Warning_Tone_And_No_Duration()
    {
        string folder = Path.Combine(_dir, "SESSION_20261028_120000");
        Directory.CreateDirectory(folder);
        File.WriteAllText(
            Path.Combine(folder, FlightSessionEntry.ManifestFileName),
            """
            {
              "id": "SESSION_20261028_120000",
              "status": "active",
              "startedAt": "2026-10-28T12:00:00+00:00",
              "frames": 10,
              "trackPoints": 4
            }
            """);

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));

        Assert.False(session.IsComplete);
        Assert.Equal("INTERRUPTED", session.StatusText);
        Assert.Equal("—", session.DurationText);
        Assert.Equal("—", session.EndedText);
        Assert.Equal("10", session.FramesText);
    }

    [Fact]
    public void Stop_And_Record_Are_Safe_Without_An_Active_Session()
    {
        using var recorder = new FlightSessionRecorder(_dir, () => _now);

        Assert.Null(recorder.Stop());
        Assert.False(recorder.Record(Packet(-6.2, 106.8, 100, 8, "F", "REPLAY_OK")));
        Assert.False(recorder.IsRecording);
        Assert.Empty(FlightSessionRecorder.LoadSessions(_dir));
    }

    [Fact]
    public void Starting_Twice_With_The_Same_Clock_Rotates_The_Folder()
    {
        using var recorder = new FlightSessionRecorder(_dir, () => _now);

        Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
        string first = recorder.CurrentDirectory!;
        recorder.Stop();

        Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
        string second = recorder.CurrentDirectory!;
        recorder.Stop();

        Assert.NotEqual(first, second);
        Assert.Equal(2, FlightSessionRecorder.LoadSessions(_dir).Count);
    }

    [Fact]
    public void Missing_Frame_Log_Is_Reported()
    {
        IReadOnlyList<SessionFrame> frames =
            FlightSessionRecorder.LoadFrames(Path.Combine(_dir, "missing.jsonl"), out string? error);

        Assert.Empty(frames);
        Assert.Contains("no frame log", error);
        Assert.Empty(FlightSessionRecorder.ReadTrack(Path.Combine(_dir, "missing.csv")));
    }

    [Fact]
    public void Bundle_Contains_The_Whole_Session_And_Refuses_An_Inside_Path()
    {
        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
            recorder.Record(Packet(-6.2, 106.8, 100, 8, "F", "REPLAY_OK"));
            recorder.Stop();
        }

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        File.WriteAllText(Path.Combine(session.DirectoryPath, FlightSessionEntry.EventsFileName), "{}");

        string zip = Path.Combine(_dir, "session.zip");
        Assert.True(FlightSessionRecorder.ExportBundle(session, zip, out string? error), error);

        using (ZipArchive archive = ZipFile.OpenRead(zip))
        {
            var names = archive.Entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            Assert.Contains(FlightSessionEntry.ManifestFileName, names);
            Assert.Contains(FlightSessionEntry.TrackFileName, names);
            Assert.Contains(FlightSessionEntry.FramesFileName, names);
            Assert.Contains(FlightSessionEntry.EventsFileName, names);
        }

        Assert.False(FlightSessionRecorder.ExportBundle(
            session,
            Path.Combine(session.DirectoryPath, "inside.zip"),
            out string? insideError));
        Assert.Contains("outside", insideError);
    }

    [Fact]
    public void Notes_Round_Trip_And_Export_As_A_Markdown_Cell()
    {
        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
            recorder.Stop();
        }

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        Assert.True(
            FlightSessionRecorder.UpdateNotes(session, "Taxi | check\nline", out string? error),
            error);

        FlightSessionEntry updated = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        Assert.Equal("Taxi | check\nline", updated.Manifest.Notes);
        Assert.Equal("Taxi | check\nline", updated.NotesText);

        string summaryPath = Path.Combine(_dir, "notes.md");
        Assert.True(FlightSessionRecorder.ExportSummary(updated, summaryPath, out string? summaryError), summaryError);
        string summary = File.ReadAllText(summaryPath);
        Assert.Contains("| Notes | Taxi \\| check line |", summary);
    }

    [Fact]
    public void Delete_Removes_A_Recorded_Session_And_Refuses_Other_Folders()
    {
        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
            recorder.Stop();
        }

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        Assert.True(FlightSessionRecorder.DeleteSession(session, out string? error), error);
        Assert.False(Directory.Exists(session.DirectoryPath));

        string other = Path.Combine(_dir, "not-a-session");
        Directory.CreateDirectory(other);
        var bogus = new FlightSessionEntry(other, new FlightSessionManifest { Id = "not-a-session" });
        Assert.False(FlightSessionRecorder.DeleteSession(bogus, out string? refused));
        Assert.Contains("not a recorded session", refused);
        Assert.True(Directory.Exists(other));
    }

    [Fact]
    public void Gpx_Export_Rejects_A_Session_With_No_Fixes()
    {
        using (var recorder = new FlightSessionRecorder(_dir, () => _now))
        {
            Assert.True(recorder.Start(new FlightSessionOptions { Directory = _dir }), recorder.LastError);
            Assert.True(recorder.Record(Packet(0, 0, 100, 8, "F", "REPLAY_OK")));
            recorder.Stop();
        }

        FlightSessionEntry session = Assert.Single(FlightSessionRecorder.LoadSessions(_dir));
        Assert.False(FlightSessionRecorder.ExportTrackGpx(session, Path.Combine(_dir, "none.gpx"), out string? error));
        Assert.Contains("no GPS track", error);
    }

    private static TelemetryPacket Packet(
        double latitude,
        double longitude,
        double altitude,
        int satellites,
        string mode,
        string softwareState)
        => new()
        {
            Container = new ContainerTelemetry
            {
                Latitude = latitude,
                Longitude = longitude,
                Altitude = altitude,
                GpsSatellites = satellites,
                Mode = mode,
                SoftwareState = softwareState,
                Voltage = 12.5,
                Temperature = 30.0,
                PacketCount = 1,
            },
            RawLine = string.Create(
                CultureInfo.InvariantCulture,
                $"RAW,{latitude},{longitude},{altitude}"),
            RawFields = Array.Empty<string>(),
            ReceivedAt = DateTimeOffset.Parse("2026-10-28T12:00:00Z", CultureInfo.InvariantCulture),
        };
}
