using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gcs.Core.Storage;

namespace Gcs.Transport.Settings;

/// <summary>
/// Loads and saves <see cref="AppSettings"/> as appsettings.json under the station data
/// root (never the install directory). The MQTT password and the MapTiler key are passed through
/// <see cref="ISecretProtector"/> before it reaches disk and recovered after loading;
/// legacy plaintext values still load so the next save migrates them. Never throws: a
/// missing file yields the defaults, a broken file yields the defaults plus
/// <see cref="LastError"/>, and a failed write reports false plus <see cref="LastError"/>.
/// </summary>
public sealed class AppSettingsStore
{
    public const string FileName = "appsettings.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly ISecretProtector _protector;

    public AppSettingsStore(ISecretProtector protector, string? path = null)
    {
        _protector = protector ?? throw new ArgumentNullException(nameof(protector));
        Path = path ?? DefaultPath;
    }

    /// <summary>Default location: the per-user station data root.</summary>
    public static string DefaultPath => GcsDataPaths.SettingsFile;

    /// <summary>Full path of the settings file this store reads and writes.</summary>
    public string Path { get; }

    /// <summary>Human readable reason for the last failed load or save; null when everything worked.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// Reads the settings file. Missing file is not an error (first run): defaults are returned
    /// with <see cref="LastError"/> still null. A corrupt file also returns the defaults but
    /// records the reason, so the UI can tell the user their old settings were ignored.
    /// A password that cannot be decrypted is cleared and reported, while the rest of the
    /// settings still load.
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

            var settings = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (settings is null)
            {
                LastError = $"{FileName} contained no settings object; defaults used.";
                return new AppSettings();
            }

            var normalized = settings.Normalized();

            string mapKey = string.Empty;
            string? mapKeyError = null;
            try
            {
                mapKey = _protector.Unprotect(normalized.MapTilerKey);
            }
            catch (CryptographicException)
            {
                mapKeyError = "The saved MapTiler key could not be decrypted on this PC; enter it again.";
            }

            normalized = normalized with { MapTilerKey = mapKey };

            string password;
            try
            {
                password = _protector.Unprotect(normalized.Mqtt.Password);
            }
            catch (CryptographicException)
            {
                LastError = "The saved MQTT password could not be decrypted on this PC; enter it again.";
                return normalized with
                {
                    Mqtt = normalized.Mqtt with { Password = string.Empty },
                };
            }

            LastError = mapKeyError;
            return normalized with
            {
                Mqtt = normalized.Mqtt with { Password = password },
            };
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
            var stored = normalized with
            {
                MapTilerKey = _protector.Protect(normalized.MapTilerKey),
                Mqtt = normalized.Mqtt with
                {
                    Password = _protector.Protect(normalized.Mqtt.Password),
                },
            };

            var directory = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var tempPath = Path + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(stored, JsonOptions), Encoding.UTF8);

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
        catch (CryptographicException ex)
        {
            LastError = $"Could not protect a saved secret: {ex.Message}";
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            LastError = $"Could not write {FileName}: {ex.Message}";
            return false;
        }
    }
}
