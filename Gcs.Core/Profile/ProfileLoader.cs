using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gcs.Core.Profile;

/// <summary>
/// Reads and writes mission-profile JSON (camelCase, versioned, comments and trailing
/// commas allowed). Load failures are reported via <see cref="LastError"/> and the
/// caller falls back to the built-in legacy profile — an unreadable profile file must
/// never stop the station from starting.
/// </summary>
public sealed class ProfileLoader
{
    /// <summary>Default file name, resolved next to the executable by the app.</summary>
    public const string FileName = "mission-profile.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Human-readable reason the last load failed, or null.</summary>
    public string? LastError { get; private set; }

    /// <summary>Parses and validates a profile document; null on error (see <see cref="LastError"/>).</summary>
    public MissionProfile? FromJson(string json)
    {
        try
        {
            var profile = JsonSerializer.Deserialize<MissionProfile>(json, JsonOptions);
            if (profile is null)
            {
                LastError = "Profile document is empty.";
                return null;
            }

            return Accept(profile);
        }
        catch (JsonException ex)
        {
            LastError = $"Invalid profile JSON: {ex.Message}";
            return null;
        }
    }

    /// <summary>
    /// Loads the profile from <paramref name="path"/> (default: mission-profile.json in
    /// the working directory); falls back to the legacy profile when the file is missing
    /// or invalid, with the reason in <see cref="LastError"/>.
    /// </summary>
    public MissionProfile LoadOrDefault(string? path = null)
    {
        string file = path ?? FileName;

        if (!File.Exists(file))
        {
            LastError = null;
            return LegacyMissionProfile.Create();
        }

        try
        {
            return FromJson(File.ReadAllText(file)) ?? LegacyMissionProfile.Create();
        }
        catch (IOException ex)
        {
            LastError = $"Cannot read '{file}': {ex.Message}";
            return LegacyMissionProfile.Create();
        }
        catch (UnauthorizedAccessException ex)
        {
            LastError = $"Cannot read '{file}': {ex.Message}";
            return LegacyMissionProfile.Create();
        }
    }

    /// <summary>Serializes a profile to the canonical JSON document.</summary>
    public string ToJson(MissionProfile profile) => JsonSerializer.Serialize(profile, JsonOptions);

    private MissionProfile? Accept(MissionProfile profile)
    {
        IReadOnlyList<string> errors = profile.Validate();

        if (errors.Count > 0)
        {
            var text = new StringBuilder();
            foreach (string error in errors)
                text.AppendLine(error);
            LastError = text.ToString().TrimEnd();
            return null;
        }

        LastError = null;
        return profile;
    }
}
