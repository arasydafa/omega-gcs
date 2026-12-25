using Gcs.Core.Models;

namespace Gcs.Core.Profile;

/// <summary>One profile limit breached by the latest frame, ready for the dashboard to colour.</summary>
public sealed record LimitAlarm
{
    /// <summary>The frame section the limit targets: "container" or a payload block name.</summary>
    public string Scope { get; init; } = "container";

    /// <summary>The offending field, canonical or custom.</summary>
    public string Field { get; init; } = string.Empty;

    /// <summary>The offending reading, already scaled to canonical units.</summary>
    public double Value { get; init; }

    /// <summary>The limit's declared severity, normalized to "warn" or "danger".</summary>
    public string Severity { get; init; } = "warn";
}

/// <summary>
/// Evaluates the mission profile's dashboard limits (see <see cref="FieldLimit"/>) against a
/// live frame: a bounded field whose reading falls outside min..max raises its severity,
/// everything else stays silent, so a healthy reading never lights up.
///
/// Scope "container" reads the container section, any other scope matches a payload block
/// by its wire <see cref="PayloadTelemetry.Block"/>; unknown or text fields are skipped —
/// the profile validator already rejects those at load time, so reaching this code with
/// them means the frame simply carries nothing to compare.
/// </summary>
public static class FieldLimits
{
    /// <summary>Severity of a reading with no limit or a limit satisfied (never coloured).</summary>
    public const string OkSeverity = "ok";

    /// <summary>
    /// Every limit breached by <paramref name="packet"/>, in declaration order. An empty
    /// list means every declared limit is in range (or none are numeric and bounded).
    /// </summary>
    public static IReadOnlyList<LimitAlarm> Evaluate(
        IReadOnlyList<FieldLimit> limits, TelemetryPacket packet)
    {
        if (limits.Count == 0)
            return Array.Empty<LimitAlarm>();

        List<LimitAlarm>? alarms = null;

        foreach (FieldLimit limit in limits)
        {
            if (!TryRead(limit, packet, out double value))
                continue;

            bool breached = (limit.Min is double min && value < min)
                || (limit.Max is double max && value > max);

            if (!breached)
                continue;

            (alarms ??= new List<LimitAlarm>()).Add(new LimitAlarm
            {
                Scope = limit.Scope,
                Field = limit.Field,
                Value = value,
                Severity = string.Equals(limit.Severity, "danger", StringComparison.OrdinalIgnoreCase)
                    ? "danger"
                    : "warn",
            });
        }

        return alarms ?? (IReadOnlyList<LimitAlarm>)Array.Empty<LimitAlarm>();
    }

    /// <summary>Resolves the limit's scope + field to a number: canonical name, then custom field.</summary>
    private static bool TryRead(FieldLimit limit, TelemetryPacket packet, out double value)
    {
        value = 0.0;
        string field = limit.Field?.Trim() ?? string.Empty;

        if (field.Length == 0)
            return false;

        // A stream frame is addressed by stream and column name.
        if (packet.Stream is { } stream)
        {
            if (!string.Equals(limit.Scope, stream, StringComparison.OrdinalIgnoreCase))
                return false;

            double? number = packet.Values
                .FirstOrDefault(entry => string.Equals(entry.Name, field, StringComparison.OrdinalIgnoreCase))?.Number;
            value = number ?? 0;
            return number is not null;
        }

        if (string.Equals(limit.Scope, "container", StringComparison.OrdinalIgnoreCase))
            return TryNumber(field, packet.Container, out value);

        foreach (PayloadTelemetry payload in packet.Payloads)
        {
            if (string.Equals(payload.Block, limit.Scope, StringComparison.OrdinalIgnoreCase))
                return TryNumber(field, payload, out value);
        }

        return false;
    }

    private static bool TryNumber(string field, ContainerTelemetry container, out double value)
    {
        switch (field)
        {
            case "teamId":
                value = container.TeamId;
                return true;
            case "packetCount":
                value = container.PacketCount;
                return true;
            case "altitude":
                value = container.Altitude;
                return true;
            case "temperature":
                value = container.Temperature;
                return true;
            case "voltage":
                value = container.Voltage;
                return true;
            case "latitude":
                value = container.Latitude;
                return true;
            case "longitude":
                value = container.Longitude;
                return true;
            case "gpsAltitude":
                value = container.GpsAltitude;
                return true;
            case "gpsSatellites":
                value = container.GpsSatellites;
                return true;
            case "sp1PacketCount":
                value = container.Sp1PacketCount;
                return true;
            case "sp2PacketCount":
                value = container.Sp2PacketCount;
                return true;
            default:
                return TryCustom(field, container.CustomFields, out value);
        }
    }

    private static bool TryNumber(string field, PayloadTelemetry payload, out double value)
    {
        switch (field)
        {
            case "teamId":
                value = payload.TeamId;
                return true;
            case "packetCount":
                value = payload.PacketCount;
                return true;
            case "altitude":
                value = payload.Altitude;
                return true;
            case "temperature":
                value = payload.Temperature;
                return true;
            case "rotationRate":
                value = payload.RotationRate;
                return true;
            default:
                return TryCustom(field, payload.CustomFields, out value);
        }
    }

    private static bool TryCustom(string field, IReadOnlyList<CustomFieldValue> custom, out double value)
    {
        foreach (CustomFieldValue entry in custom)
        {
            if (entry.IsNumeric && string.Equals(entry.Name, field, StringComparison.Ordinal))
            {
                value = entry.Number;
                return true;
            }
        }

        value = 0.0;
        return false;
    }
}
