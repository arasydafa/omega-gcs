using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gcs.Transport.Mqtt;

/// <summary>
/// MQTT settings. Persisted to appsettings.json by the settings screen; the topic is
/// always derived from the team id, never entered by hand.
/// </summary>
public sealed record MqttOptions
{
    /// <summary>Off by default: MQTT is an optional side channel.</summary>
    public bool Enabled { get; init; }

    public string Host { get; init; } = "broker.hivemq.com";

    public int Port { get; init; } = 1883;

    public string Username { get; init; } = string.Empty;

    /// <summary>Persisted to the local appsettings.json so the link can be re-established;
    /// never logged, never published.</summary>
    public string Password { get; init; } = string.Empty;

    public int TeamId { get; init; } = 2722;

    /// <summary>Override only when a stable client id is needed; empty derives "gcs-&lt;team&gt;".</summary>
    public string ClientId { get; init; } = string.Empty;

    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>Auto-derived topic: teams/{TeamId}.</summary>
    [JsonIgnore]
    public string Topic => $"teams/{TeamId}";

    [JsonIgnore]
    public string EffectiveClientId => string.IsNullOrWhiteSpace(ClientId) ? $"gcs-{TeamId}" : ClientId;

    /// <summary>Serializes the full options, password included: the settings screen must be able
    /// to persist the broker password locally so the link can be re-established on the next run.
    /// Never logged and never published to MQTT.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, JsonOptions);

    public static MqttOptions FromJson(string json)
        => JsonSerializer.Deserialize<MqttOptions>(json, JsonOptions) ?? new MqttOptions();

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };
}
