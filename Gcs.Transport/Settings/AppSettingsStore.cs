using System.Text;
using System.Text.Json;

namespace Gcs.Transport.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as appsettings.json next to the executable.
/// Never throws: a missing file yields the defaults, a broken file yields the defaults plus
/// <see cref="LastError"/>, and a failed write reports false plus <see cref="LastError"/>.
/// </summary>
public sealed class AppSettingsStore
{
    public const string FileName = "appsettings.json";

    /// <summary>Default location: appsettings.json in the app's base directory.</summary>
    public static string DefaultPath => System.IO.Path.Combine(AppContext.BaseDirectory, FileName);

    public AppSettingsStore(string? path = null) => Path = path ?? DefaultPath;

    /// <summary>Full path of the settings file this store reads and writes.</summary>
    public string Path { get; }

    /// <summary>Human readable reason for the last failed load or save; null when everything worked.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Reads the settings file. Missing file is not an error (first run): defaults are returned
    /// with <see cref="LastError"/> still null. A corrupt file also returns the defaults but
    /// records the reason, so the UI can tell the user their old settings were ignored.
    /// </summary>
    public AppSettings Load()
    {
        try
        {
            if (!File.Exists(Path))
            {
                LastError = null;
                return new AppSettings();
            }

            var json = File.ReadAllText(Path, Encoding.UTF8);
            if (string.IsNullOrWhiteSpace(json))
            {
                LastError = null;
                return new AppSettings();
            }

            var settings = JsonSerializer.Deserialize<AppSettings>(json, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
            });
            if (settings is null)
            {
                LastError = $"{FileName} contained no settings object; defaults used.";
                return new AppSettings();
            }

            LastError = null;
            return settings.Normalized();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"Could not read {FileName}: {ex.Message}";
            return new AppSettings();
        }
    }

    /// <summary>
    /// Writes the settings atomically (temp file + replace) so a crash mid-write cannot
    /// destroy the previous file. Returns false and sets <see cref="LastError"/> on failure.
    /// </summary>
    public bool Save(AppSettings settings)
    {
        try
        {
            var normalized = settings.Normalized();
            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = Path + ".tmp";
            File.WriteAllText(tempPath, normalized.ToJson(), Encoding.UTF8);

            if (File.Exists(Path))
            {
                File.Replace(tempPath, Path, destinationBackupFileName: null, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(tempPath, Path);
            }

            LastError = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"Could not write {FileName}: {ex.Message}";
            return false;
        }
    }
}
