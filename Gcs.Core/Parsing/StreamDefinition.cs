using System.Text.Json.Serialization;

namespace Gcs.Core.Parsing;

/// <summary>What a field means to the station, whatever the mission calls it.</summary>
public static class FieldRoles
{
    public const string TeamId = "teamId";
    public const string MissionTime = "missionTime";
    public const string PacketCount = "packetCount";
    public const string Mode = "mode";
    public const string State = "state";
    public const string Altitude = "altitude";
    public const string Temperature = "temperature";
    public const string Voltage = "voltage";
    public const string GpsTime = "gpsTime";
    public const string Latitude = "latitude";
    public const string Longitude = "longitude";
    public const string GpsAltitude = "gpsAltitude";
    public const string Satellites = "satellites";
    public const string CommandEcho = "commandEcho";
    public const string AccelX = "accelX";
    public const string AccelY = "accelY";
    public const string AccelZ = "accelZ";
    public const string MagX = "magX";
    public const string MagY = "magY";
    public const string MagZ = "magZ";

    public static bool IsNumeric(string role)
        => role is PacketCount or Altitude or Temperature or Voltage
            or Latitude or Longitude or GpsAltitude or Satellites
            or AccelX or AccelY or AccelZ or MagX or MagY or MagZ;

    public static readonly IReadOnlyList<string> All =
    [
        TeamId, MissionTime, PacketCount, Mode, State, Altitude, Temperature,
        Voltage, GpsTime, Latitude, Longitude, GpsAltitude, Satellites, CommandEcho,
        AccelX, AccelY, AccelZ, MagX, MagY, MagZ,
    ];
}

/// <summary>One column of a stream's frame.</summary>
public sealed record StreamField
{
    public string Name { get; init; } = string.Empty;

    public int Index { get; init; } = -1;

    /// <summary>"int", "double" or "text" (the default).</summary>
    public string Type { get; init; } = "text";

    public string Unit { get; init; } = string.Empty;

    /// <summary>One of <see cref="FieldRoles"/>, or null for a plain value.</summary>
    public string? Role { get; init; }

    [JsonIgnore]
    public bool IsNumeric
        => Type?.Trim().ToLowerInvariant() is "int" or "double";
}

/// <summary>
/// One kind of packet on the link: a device or message type with its own column layout.
/// A frame belongs to the first stream whose match field fits.
/// </summary>
public sealed record StreamDefinition
{
    public string Name { get; init; } = string.Empty;

    /// <summary>Frame position that identifies the stream; -1 matches every frame.</summary>
    public int MatchIndex { get; init; } = -1;

    public string? MatchEquals { get; init; }

    public string? MatchSuffix { get; init; }

    public IReadOnlyList<StreamField> Fields { get; init; } = Array.Empty<StreamField>();

    /// <summary>
    /// Exact number of columns in this stream's frame, for frames that carry columns
    /// the profile does not name (a checksum, spares). 0 = up to the last named field.
    /// </summary>
    public int FieldCount { get; init; }

    /// <summary>
    /// CSV file written for this stream; "{team}" and "{stream}" are replaced.
    /// Empty uses "Flight_{team}_{stream}.csv".
    /// </summary>
    public string? ExportFile { get; init; }

    public bool Matches(IReadOnlyList<string> fields)
    {
        if (MatchIndex < 0)
            return true;
        if (MatchIndex >= fields.Count)
            return false;

        string value = fields[MatchIndex].Trim();
        if (!string.IsNullOrEmpty(MatchEquals))
            return value.Equals(MatchEquals, StringComparison.OrdinalIgnoreCase);
        return !string.IsNullOrEmpty(MatchSuffix)
            && value.EndsWith(MatchSuffix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Columns up to the last named field.</summary>
    [JsonIgnore]
    public int RequiredFields => Fields.Count == 0 ? 0 : Fields.Max(column => column.Index) + 1;

    [JsonIgnore]
    public int ExpectedFields => FieldCount > 0 ? FieldCount : RequiredFields;

    /// <summary>The CSV file name for this stream and team.</summary>
    public string ExportFileName(string team)
        => (string.IsNullOrWhiteSpace(ExportFile) ? "Flight_{team}_{stream}.csv" : ExportFile)
            .Replace("{team}", team, StringComparison.OrdinalIgnoreCase)
            .Replace("{stream}", Name, StringComparison.OrdinalIgnoreCase);
}
