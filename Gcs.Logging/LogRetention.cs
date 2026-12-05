using System.Globalization;

namespace Gcs.Logging;

/// <summary>Outcome of a diagnostics retention scan or cleanup.</summary>
public sealed record RetentionResult(int Files, long Bytes, IReadOnlyList<string> Errors)
{
    public bool HasErrors => Errors.Count > 0;
}

/// <summary>
/// Retention for the diagnostic folders only: raw link captures, daily station events and
/// crash reports. Flight sessions and the cumulative CSV logs are deliberately out of
/// scope, so a cleanup can never delete a flight record.
/// </summary>
public static class LogRetention
{
    public static readonly string[] DiagnosticFolders = ["Raw", "Events", "Crash"];

    /// <summary>Counts diagnostic files older than <paramref name="cutoffUtc"/> without deleting.</summary>
    public static RetentionResult ScanDiagnostics(string dataDirectory, DateTimeOffset cutoffUtc)
    {
        var files = new List<string>();
        var errors = new List<string>();

        foreach (string file in Enumerate(dataDirectory, errors))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < cutoffUtc.UtcDateTime)
                    files.Add(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
            }
        }

        return new RetentionResult(files.Count, files.Sum(SizeOf), errors);
    }

    /// <summary>Deletes diagnostic files older than <paramref name="cutoffUtc"/>.</summary>
    public static RetentionResult CleanDiagnostics(string dataDirectory, DateTimeOffset cutoffUtc)
    {
        RetentionResult scan = ScanDiagnostics(dataDirectory, cutoffUtc);
        var errors = new List<string>(scan.Errors);
        int deleted = 0;
        long bytes = 0;

        foreach (string folder in DiagnosticFolders)
        {
            string path = Path.Combine(dataDirectory, folder);
            if (!Directory.Exists(path))
                continue;

            foreach (string file in Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    if (File.GetLastWriteTimeUtc(file) >= cutoffUtc.UtcDateTime)
                        continue;

                    long size = SizeOf(file);
                    File.Delete(file);
                    deleted++;
                    bytes += size;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    errors.Add($"{Path.GetFileName(file)}: {ex.Message}");
                }
            }
        }

        return new RetentionResult(deleted, bytes, errors);
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes.ToString(CultureInfo.InvariantCulture)} B";
        if (bytes < 1024L * 1024)
            return $"{(bytes / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB";
        if (bytes < 1024L * 1024 * 1024)
            return $"{(bytes / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} MB";
        return $"{(bytes / (1024.0 * 1024 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} GB";
    }

    private static IEnumerable<string> Enumerate(string dataDirectory, List<string> errors)
    {
        foreach (string folder in DiagnosticFolders)
        {
            string path = Path.Combine(dataDirectory, folder);
            if (!Directory.Exists(path))
                continue;

            string[] files;
            try
            {
                files = Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errors.Add($"{folder}: {ex.Message}");
                continue;
            }

            foreach (string file in files)
                yield return file;
        }
    }

    private static long SizeOf(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }
}
