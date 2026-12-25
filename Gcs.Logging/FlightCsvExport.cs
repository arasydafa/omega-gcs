namespace Gcs.Logging;

/// <summary>Copies one flight's CSV logs out of its session folder, for a USB drive.</summary>
public static class FlightCsvExport
{
    /// <summary>Folder inside a session that holds that flight's CSV logs.</summary>
    public const string FolderName = "csv";

    public static string[] Files(string sessionDirectory)
    {
        string source = Path.Combine(sessionDirectory, FolderName);
        return Directory.Exists(source) ? Directory.GetFiles(source, "*.csv") : Array.Empty<string>();
    }

    /// <summary>Names in <paramref name="target"/> that copying would replace.</summary>
    public static string[] Conflicts(string sessionDirectory, string target)
        => Files(sessionDirectory)
            .Select(file => Path.GetFileName(file))
            .Where(name => File.Exists(Path.Combine(target, name)))
            .ToArray();

    /// <summary>Copies every log under its own name. Returns how many files were written.</summary>
    public static int Copy(string sessionDirectory, string target, bool overwrite)
    {
        string[] files = Files(sessionDirectory);
        Directory.CreateDirectory(target);

        foreach (string file in files)
        {
            // The live logger may still hold the file open for writing.
            using var source = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var copy = new FileStream(
                Path.Combine(target, Path.GetFileName(file)),
                overwrite ? FileMode.Create : FileMode.CreateNew, FileAccess.Write);
            source.CopyTo(copy);
        }

        return files.Length;
    }
}
