using System.Text.Json;
using Gcs.Core.Parsing;

namespace Gcs.Core.Profile;

/// <summary>The streams of a profile and their limits, as the editor shows them.</summary>
public sealed record StreamsDocument
{
    public IReadOnlyList<StreamDefinition> Streams { get; init; } = Array.Empty<StreamDefinition>();

    public IReadOnlyList<FieldLimit> Limits { get; init; } = Array.Empty<FieldLimit>();

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
        // A misspelled name would otherwise drop a limit without a word.
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static string Write(MissionProfile profile)
        => JsonSerializer.Serialize(new StreamsDocument { Streams = profile.Streams, Limits = profile.Limits }, Options);

    /// <summary>Null with <paramref name="error"/> when the text cannot be read.</summary>
    public static StreamsDocument? Read(string json, out string? error)
    {
        try
        {
            StreamsDocument? document = JsonSerializer.Deserialize<StreamsDocument>(json, Options);
            error = document is null || document.Streams is null || document.Limits is null
                    || document.Streams.Count == 0
                ? "The streams document needs at least one stream and a limits list."
                : null;
            return error is null ? document : null;
        }
        catch (JsonException ex)
        {
            error = $"Invalid streams JSON: {ex.Message}";
            return null;
        }
    }
}
