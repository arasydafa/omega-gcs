using Gcs.Logging;

namespace Gcs.Tests;

public sealed class LogRetentionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "gcs-tests", Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-05T12:00:00Z");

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
    public void Scan_And_Clean_Only_Touch_Old_Diagnostic_Files()
    {
        Directory.CreateDirectory(Path.Combine(_dir, "Raw"));
        Directory.CreateDirectory(Path.Combine(_dir, "Events"));
        Directory.CreateDirectory(Path.Combine(_dir, "Crash"));
        Directory.CreateDirectory(Path.Combine(_dir, "Sessions", "SESSION_1"));

        string oldRaw = Write("Raw", "old.jsonl", old: true);
        string newRaw = Write("Raw", "new.jsonl", old: false);
        string oldEvent = Write("Events", "EVENTS_old.jsonl", old: true);
        string oldCrash = Write("Crash", "CRASH_old.txt", old: true);
        string session = Path.Combine(_dir, "Sessions", "SESSION_1", "session.json");
        File.WriteAllText(session, "{}");
        File.SetLastWriteTimeUtc(session, Now.AddDays(-200).UtcDateTime);
        string csv = Path.Combine(_dir, "FLIGHT_2722_C.csv");
        File.WriteAllText(csv, "row");
        File.SetLastWriteTimeUtc(csv, Now.AddDays(-200).UtcDateTime);

        RetentionResult scan = LogRetention.ScanDiagnostics(_dir, Now.AddDays(-90));
        Assert.Equal(3, scan.Files);
        Assert.True(scan.Bytes > 0);
        Assert.False(scan.HasErrors);

        RetentionResult cleaned = LogRetention.CleanDiagnostics(_dir, Now.AddDays(-90));
        Assert.Equal(3, cleaned.Files);
        Assert.True(cleaned.Bytes > 0);

        Assert.False(File.Exists(oldRaw));
        Assert.False(File.Exists(oldEvent));
        Assert.False(File.Exists(oldCrash));
        Assert.True(File.Exists(newRaw));
        Assert.True(File.Exists(session));
        Assert.True(File.Exists(csv));
    }

    [Fact]
    public void Missing_Directories_Are_Not_An_Error()
    {
        RetentionResult result = LogRetention.CleanDiagnostics(_dir, Now);

        Assert.Equal(0, result.Files);
        Assert.Equal(0, result.Bytes);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void FormatBytes_Uses_A_Readable_Unit()
    {
        Assert.Equal("512 B", LogRetention.FormatBytes(512));
        Assert.Equal("1.5 KB", LogRetention.FormatBytes(1536));
        Assert.Equal("2.0 MB", LogRetention.FormatBytes(2 * 1024 * 1024));
    }

    private string Write(string folder, string name, bool old)
    {
        string path = Path.Combine(_dir, folder, name);
        File.WriteAllText(path, new string('x', 128));
        File.SetLastWriteTimeUtc(path, Now.AddDays(old ? -120 : -1).UtcDateTime);
        return path;
    }
}
