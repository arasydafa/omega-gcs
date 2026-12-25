using System.Globalization;
using Gcs.Core.Models;

namespace Gcs.Core.Parsing;

public sealed partial class TelemetryParser
{
    private ParseResult ParseStream(string raw, string[] fields)
    {
        StreamDefinition? stream = null;
        int position = 0;
        for (; position < Schema.Streams.Count; position++)
        {
            if (Schema.Streams[position].Matches(fields))
            {
                stream = Schema.Streams[position];
                break;
            }
        }

        if (stream is null)
            return ParseResult.Fail(ParseError.UnknownStream,
                "Frame matches none of the profile's streams.", raw, fields);

        if (fields.Length != stream.ExpectedFields)
            return ParseResult.Fail(ParseError.FieldCountMismatch,
                $"Stream '{stream.Name}' has {stream.ExpectedFields} fields, got {fields.Length}.",
                raw, fields);

        var values = new List<StreamValue>(stream.Fields.Count);
        var roles = new Dictionary<string, StreamValue>(StringComparer.Ordinal);

        foreach (StreamField field in stream.Fields.OrderBy(f => f.Index))
        {
            string text = fields[field.Index].Trim();
            double? number = null;

            // A blank number (no GPS fix yet) is "no value", not a bad frame.
            if (field.IsNumeric && text.Length > 0)
            {
                if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                    || !double.IsFinite(parsed))
                    return Numeric(raw, fields, field.Index, text);
                number = parsed;
            }

            var value = new StreamValue(field.Name, text, field.Unit, number);
            values.Add(value);
            // A blank column carries nothing, so the role stays absent.
            if (field.Role is { } role && text.Length > 0)
                roles[role] = value;
        }

        string Text(string role) => roles.TryGetValue(role, out StreamValue? v) ? v.Text : string.Empty;
        double Number(string role) => roles.TryGetValue(role, out StreamValue? v) ? v.Number ?? 0 : 0;

        // "1001C" style identifiers carry the team number in their leading digits.
        string team = new(Text(FieldRoles.TeamId).TakeWhile(char.IsAsciiDigit).ToArray());
        int.TryParse(team, NumberStyles.Integer, CultureInfo.InvariantCulture, out int teamId);
        if (Options.ExpectedTeamId is int expected
            && roles.ContainsKey(FieldRoles.TeamId)
            && teamId != expected)
        {
            return ParseResult.Fail(ParseError.TeamIdMismatch,
                $"TeamId {Text(FieldRoles.TeamId)} does not match expected {expected}.", raw, fields);
        }

        double latitude = Number(FieldRoles.Latitude);
        double longitude = Number(FieldRoles.Longitude);
        if (Math.Abs(latitude) > 90 || Math.Abs(longitude) > 180)
            return ParseResult.Fail(ParseError.NumericError,
                "Coordinates are outside the valid range.", raw, fields);

        var container = new ContainerTelemetry
        {
            TeamId = teamId,
            MissionTime = Text(FieldRoles.MissionTime),
            PacketCount = (int)Math.Clamp(Number(FieldRoles.PacketCount), int.MinValue, int.MaxValue),
            Mode = Text(FieldRoles.Mode),
            SoftwareState = Text(FieldRoles.State),
            Altitude = Number(FieldRoles.Altitude),
            Temperature = Number(FieldRoles.Temperature),
            Voltage = Number(FieldRoles.Voltage),
            GpsTime = Text(FieldRoles.GpsTime),
            Latitude = latitude,
            Longitude = longitude,
            GpsAltitude = Number(FieldRoles.GpsAltitude),
            GpsSatellites = (int)Math.Clamp(Number(FieldRoles.Satellites), 0, int.MaxValue),
            CmdEcho = Text(FieldRoles.CommandEcho),
        };

        return ParseResult.Ok(new TelemetryPacket
        {
            Container = container,
            RawLine = raw,
            RawFields = fields,
            Stream = stream.Name,
            IsPrimary = position == 0,
            SuppliesPosition = stream.Name == Schema.PositionStream,
            Values = values,
            Roles = roles,
        }, raw, fields);
    }
}
