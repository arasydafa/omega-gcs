using System.Text.Json;
using Gcs.Logging;

namespace Gcs.Tests;

public sealed class RawSessionRecorderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));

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
    public void Captures_Timestamped_Json_Lines_With_Their_Origin()
    {
        var at = DateTimeOffset.Parse("2026-10-28T12:34:56.789Z");
        using var recorder = new RawSessionRecorder(_dir, teamId: 2722, clock: () => at);

        Assert.True(recorder.Start(), recorder.LastError);
        Assert.True(recorder.IsRecording);
        string stamp = at.ToLocalTime().ToString("yyyyMMdd_HHmmss");
        Assert.EndsWith($"RAW_2722_{stamp}.jsonl", recorder.CurrentPath);

        Assert.True(recorder.Write(RawLineKind.Rx, "2722,15:00:10,0100,C"));
        Assert.True(recorder.Write(RawLineKind.Tx, "CMD,2722,CX,ON~"));
        Assert.Equal(2, recorder.LinesWritten);
        Assert.True(recorder.Stop());

        string[] lines = File.ReadAllLines(recorder.CurrentPath!);
        Assert.Equal(3, lines.Length); // start marker + two data lines

        using JsonDocument marker = JsonDocument.Parse(lines[0]);
        Assert.Equal("session", marker.RootElement.GetProperty("kind").GetString());

        using JsonDocument rx = JsonDocument.Parse(lines[1]);
        Assert.Equal("rx", rx.RootElement.GetProperty("kind").GetString());
        Assert.Equal("2722,15:00:10,0100,C", rx.RootElement.GetProperty("text").GetString());
        Assert.Equal(at, rx.RootElement.GetProperty("at").GetDateTimeOffset());

        using JsonDocument tx = JsonDocument.Parse(lines[2]);
        Assert.Equal("tx", tx.RootElement.GetProperty("kind").GetString());
    }

    [Fact]
    public void Writes_After_Stop_Are_Ignored_And_A_New_Start_Rotates()
    {
        var at = DateTimeOffset.Parse("2026-10-28T12:34:56Z");
        using var recorder = new RawSessionRecorder(_dir, clock: () => at);

        Assert.False(recorder.Write(RawLineKind.Rx, "before start"));
        Assert.True(recorder.Start(), recorder.LastError);
        string first = recorder.CurrentPath!;
        Assert.True(recorder.Stop());
        Assert.False(recorder.IsRecording);
        Assert.False(recorder.Write(RawLineKind.Rx, "after stop"));

        Assert.True(recorder.Start(), recorder.LastError);
        Assert.True(recorder.CurrentPath != first);
        Assert.True(recorder.Write(RawLineKind.Replay, "CMD,2722,SIMP,C~"));
        recorder.Stop();
    }

    [Fact]
    public void A_Bad_Directory_Fails_Without_Throwing()
    {
        string blocker = Path.Combine(_dir, "blocker");
        Directory.CreateDirectory(_dir);
        File.WriteAllText(blocker, "not a directory");

        using var recorder = new RawSessionRecorder(blocker);
        Assert.False(recorder.Start());
        Assert.NotNull(recorder.LastError);
        Assert.False(recorder.IsRecording);
    }

    [Fact]
    public void Team_Less_Capture_Uses_The_Unprefixed_Name()
    {
        var at = DateTimeOffset.Parse("2026-10-28T12:34:56Z");
        using var recorder = new RawSessionRecorder(_dir, clock: () => at);

        Assert.True(recorder.Start(), recorder.LastError);
        Assert.Equal($"RAW_{at.ToLocalTime():yyyyMMdd_HHmmss}.jsonl", Path.GetFileName(recorder.CurrentPath));
    }
}
