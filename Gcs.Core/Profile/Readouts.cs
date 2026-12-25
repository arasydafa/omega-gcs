using System.Globalization;
using Gcs.Core.Models;
using Gcs.Core.Parsing;
using Gcs.Core.Units;

namespace Gcs.Core.Profile;

/// <summary>One value the operator may put in the readout tiles.</summary>
/// <param name="Id">Stable id that is saved: "voltage", "custom:name" or "stream:name/field".</param>
/// <param name="Scope">Limit scope of the value: "container" or a stream name.</param>
/// <param name="Field">Limit field of the value.</param>
public sealed record ReadoutDefinition(string Id, string Label, string Unit, string Scope, string Field);

/// <summary>What the mission profile offers as readouts, and how each one reads a frame.</summary>
public static class Readouts
{
    public const string Voltage = "voltage";
    public const string Temperature = "temperature";
    public const string Packets = "packets";

    public static readonly IReadOnlyList<string> Defaults = new[] { Voltage, Temperature, Packets };

    public static IReadOnlyList<ReadoutDefinition> Catalog(MissionProfile profile, UnitSystem units)
    {
        var list = new List<ReadoutDefinition>
        {
            new(Voltage, "Voltage", "V", "container", "voltage"),
            new(Temperature, "Temp", Gcs.Core.Units.Units.TemperatureUnit(units), "container", "temperature"),
            new(Packets, "Packets", string.Empty, "container", "packetCount"),
        };

        foreach (FieldBinding binding in profile.CustomContainerFields())
        {
            string label = binding.Label.Length > 0 ? binding.Label : binding.Field;
            list.Add(new("custom:" + binding.Field, label, binding.Unit, "container", binding.Field));
        }

        string? positionStream = profile.PositionStream();
        for (int i = 0; i < profile.Streams.Count; i++)
        {
            StreamDefinition stream = profile.Streams[i];
            foreach (StreamField field in stream.Fields)
            {
                // The first stream's role fields, and the position, already have their own place.
                bool onScreen = !string.IsNullOrEmpty(field.Role)
                    && (i == 0 || (stream.Name == positionStream
                        && field.Role is FieldRoles.Latitude or FieldRoles.Longitude));
                if (field.Name.Length == 0 || onScreen)
                    continue;

                list.Add(new(
                    $"stream:{stream.Name}/{field.Name}", $"{stream.Name} {field.Name}",
                    field.Unit, stream.Name, field.Name));
            }
        }

        return list;
    }

    /// <summary>
    /// Where the profile's limit for a readout is declared. A stream names its own columns,
    /// so a built-in readout finds them through the role.
    /// </summary>
    public static (string Scope, string Field) LimitTarget(
        ReadoutDefinition readout, MissionProfile profile, TelemetryPacket packet)
    {
        string? role = readout.Id switch
        {
            Voltage => FieldRoles.Voltage,
            Temperature => FieldRoles.Temperature,
            Packets => FieldRoles.PacketCount,
            _ => null,
        };
        StreamDefinition? stream = profile.Streams.FirstOrDefault(entry => entry.Name == packet.Stream);

        return role is null || stream is null
            ? (readout.Scope, readout.Field)
            : (stream.Name, stream.Fields.FirstOrDefault(column => column.Role == role)?.Name ?? string.Empty);
    }

    /// <summary>The saved choice without ids the profile no longer offers; the defaults when none is left.</summary>
    public static IReadOnlyList<ReadoutDefinition> Select(
        IReadOnlyList<ReadoutDefinition> catalog, IReadOnlyList<string>? saved)
    {
        ReadoutDefinition[] chosen = Pick(catalog, saved);
        return chosen.Length > 0 ? chosen : Pick(catalog, Defaults);
    }

    private static ReadoutDefinition[] Pick(IReadOnlyList<ReadoutDefinition> catalog, IReadOnlyList<string>? ids)
        => ids is null ? Array.Empty<ReadoutDefinition>() : catalog.Where(item => ids.Contains(item.Id)).ToArray();

    /// <summary>
    /// The text for one readout, or null when this frame says nothing about it (another
    /// stream's frame), so the tile keeps what it shows.
    /// </summary>
    public static string? Read(ReadoutDefinition readout, TelemetryPacket packet, UnitSystem units)
    {
        if (readout.Id.StartsWith("stream:", StringComparison.Ordinal))
        {
            if (!string.Equals(packet.Stream, readout.Scope, StringComparison.OrdinalIgnoreCase))
                return null;

            return packet.Values
                .FirstOrDefault(value => string.Equals(value.Name, readout.Field, StringComparison.OrdinalIgnoreCase))
                ?.Text;
        }

        if (!packet.IsPrimary)
            return null;

        ContainerTelemetry container = packet.Container;
        switch (readout.Id)
        {
            case Voltage:
                return packet.Has(FieldRoles.Voltage)
                    ? container.Voltage.ToString("0.00", CultureInfo.InvariantCulture) : "\u2014";
            case Temperature:
                return packet.Has(FieldRoles.Temperature)
                    ? Gcs.Core.Units.Units.FormatTemperature(container.Temperature, units) : "\u2014";
            case Packets:
                return packet.Has(FieldRoles.PacketCount)
                    ? container.PacketCount.ToString("0000", CultureInfo.InvariantCulture) : "\u2014";
        }

        CustomFieldValue? custom = container.CustomFields
            .FirstOrDefault(value => value.Name == readout.Field);
        if (custom is null)
            return "\u2014";
        return custom.IsNumeric ? custom.Number.ToString("0.###", CultureInfo.InvariantCulture) : custom.Text;
    }
}
