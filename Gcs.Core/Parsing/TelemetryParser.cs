using System.Collections.Concurrent;
using System.Globalization;
using Gcs.Core.Models;

namespace Gcs.Core.Parsing;

/// <summary>
/// Splitter / validator for CanSat telemetry lines.
///
/// The field layout is driven by a <see cref="TelemetrySchema"/> (canonical field name to
/// frame position, plus optional unit scaling), so the parser is mission-format agnostic.
/// The default schema is the reference firmware layout (Data_Dummy_GUI_Bamantara.ino as
/// parsed by legacy Form1.cs CheckTelemetryData), with two deliberate corrections:
/// the container latitude/longitude are taken from split[11]/split[12] (the legacy GUI
/// never assigned them, so its map marker stayed at 0,0), and everything numeric is
/// converted with the invariant culture.
///
/// The parser is stateless apart from the accept/reject counters, and never throws for
/// malformed input: bad frames are dropped and counted.
/// </summary>
public sealed partial class TelemetryParser
{
    /// <summary>Field count of the reference firmware frame.</summary>
    public const int CanonicalFieldCount = 33;

    private readonly ConcurrentDictionary<ParseError, long> _rejectedByError = new();

    private long _received;
    private long _accepted;
    private long _rejected;

    public TelemetryParser(ParserOptions? options = null, TelemetrySchema? schema = null)
    {
        Options = options ?? ParserOptions.Default;
        Schema = schema ?? TelemetrySchema.Legacy;
    }

    public ParserOptions Options { get; }

    /// <summary>Field layout this parser reads.</summary>
    public TelemetrySchema Schema { get; }

    public long ReceivedCount => Interlocked.Read(ref _received);
    public long AcceptedCount => Interlocked.Read(ref _accepted);
    public long RejectedCount => Interlocked.Read(ref _rejected);

    /// <summary>Snapshot of the reject counters, keyed by reason.</summary>
    public IReadOnlyDictionary<ParseError, long> RejectedByError
        => _rejectedByError.ToDictionary(static pair => pair.Key, static pair => pair.Value);

    public ParseResult Parse(string? line)
    {
        Interlocked.Increment(ref _received);

        ParseResult result;
        try
        {
            result = ParseCore(line);
        }
        catch (Exception ex)
        {
            // Defensive: parsing must never take the caller down.
            result = ParseResult.Fail(ParseError.NumericError,
                $"Unexpected parser failure: {ex.Message}", StripLineTerminators(line));
        }

        if (result.Success)
        {
            Interlocked.Increment(ref _accepted);
        }
        else
        {
            Interlocked.Increment(ref _rejected);
            _rejectedByError.AddOrUpdate(result.Error, 1, static (_, current) => current + 1);
        }

        return result;
    }

    private ParseResult ParseCore(string? line)
    {
        string raw = StripLineTerminators(line);

        if (string.IsNullOrWhiteSpace(raw))
            return ParseResult.Fail(ParseError.Empty, "Frame is empty.", raw);

        if (Options.RejectNonPrintable && HasNonPrintableAscii(raw))
            return ParseResult.Fail(ParseError.NonPrintable,
                "Frame contains characters outside printable ASCII.", raw);

        bool headerPresent = Options.Header.Length > 0
            && raw.StartsWith(Options.Header, StringComparison.Ordinal);
        bool footerPresent = Options.Footer.Length > 0
            && raw.EndsWith(Options.Footer, StringComparison.Ordinal);

        if (Options.StrictEnvelope)
        {
            if (!headerPresent || !footerPresent)
                return ParseResult.Fail(ParseError.EnvelopeMissing,
                    $"Strict envelope requires header '{Options.Header}' and footer '{Options.Footer}'.", raw);
        }
        // Half an envelope only exists when the wire declares both ends.
        else if (headerPresent != footerPresent && Options.Header.Length > 0 && Options.Footer.Length > 0)
        {
            return ParseResult.Fail(ParseError.EnvelopeMissing,
                $"Half envelope: headerPresent={headerPresent}, footerPresent={footerPresent}.", raw);
        }

        int start = headerPresent ? Options.Header.Length : 0;
        int end = raw.Length - (footerPresent ? Options.Footer.Length : 0);
        if (end < start)
            end = start;
        string body = raw.Substring(start, end - start);

        if (body.Length == 0)
            return ParseResult.Fail(ParseError.Empty, "Frame has no payload after its envelope.", raw);

        string[] fields = body.Split((char)Options.Delimiter);

        if (Options.TrimChars is { Length: > 0 })
        {
            fields[0] = fields[0].TrimStart(Options.TrimChars);
            fields[^1] = fields[^1].TrimEnd(Options.TrimChars);
        }

        if (Options.RequireFieldCount > 0 && fields.Length != Options.RequireFieldCount)
            return ParseResult.Fail(ParseError.FieldCountMismatch,
                $"Expected {Options.RequireFieldCount} fields, got {fields.Length}.", raw, fields);

        if (Options.Checksum is { } checksum)
        {
            string? checksumError = FrameChecksum.Validate(fields, (char)Options.Delimiter, checksum);
            if (checksumError is not null)
                return ParseResult.Fail(ParseError.ChecksumMismatch, checksumError, raw, fields);
        }

        if (Schema.Streams.Count > 0)
            return ParseStream(raw, fields);

        if (fields.Length <= Schema.MaxIndex)
            return ParseResult.Fail(ParseError.FieldCountMismatch,
                $"Frame has only {fields.Length} fields; the schema reaches index {Schema.MaxIndex}.", raw, fields);

        // Container: read every bound field in schema order; numbers are converted (and
        // scaled to canonical units) with the invariant culture, text is carried verbatim.
        var numbers = new Dictionary<string, double>(StringComparer.Ordinal);
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (SchemaField field in Schema.Container)
        {
            ParseResult? failure = ReadField(raw, fields, field, numbers, texts);
            if (failure is not null)
                return failure;
        }

        // Profile-declared custom fields ride along in wire order; the canonical
        // properties above carry the rest.
        IReadOnlyList<CustomFieldValue> customContainer = CollectCustom(
            Schema.Container, numbers, texts, TelemetrySchema.IsKnownContainerField);

        // Payload blocks, one entry per block the schema declares (a schema without
        // payload blocks yields an empty list — a container-only wire format).
        var payloads = new List<PayloadTelemetry>(Schema.Payloads.Count);

        foreach (PayloadSchema block in Schema.Payloads)
        {
            var blockNumbers = new Dictionary<string, double>(StringComparer.Ordinal);
            var blockTexts = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (SchemaField field in block.Fields)
            {
                ParseResult? failure = ReadField(raw, fields, field, blockNumbers, blockTexts);
                if (failure is not null)
                    return failure;
            }

            payloads.Add(new PayloadTelemetry
            {
                Block = block.Name,
                TeamId = ReadInt(blockNumbers, "teamId"),
                MissionTime = ReadText(blockTexts, "missionTime"),
                PacketCount = ReadInt(blockNumbers, "packetCount"),
                PacketType = ReadText(blockTexts, "packetType"),
                Altitude = ReadDouble(blockNumbers, "altitude"),
                Temperature = ReadDouble(blockNumbers, "temperature"),
                RotationRate = ReadDouble(blockNumbers, "rotationRate"),
                CustomFields = CollectCustom(
                    block.Fields, blockNumbers, blockTexts, TelemetrySchema.IsKnownPayloadField),
            });
        }

        // Team enforcement only applies when the caller configured an expected team AND
        // the wire format actually carries a team field (mission-agnostic frames pass).
        int teamId = ReadInt(numbers, "teamId");
        if (Options.ExpectedTeamId is int expected
            && Schema.HasContainerField("teamId")
            && teamId != expected)
        {
            return ParseResult.Fail(ParseError.TeamIdMismatch,
                $"TeamId {teamId} does not match expected {expected}.", raw, fields);
        }

        // Coordinates are universal: whatever the mission, a latitude outside [-90, 90]
        // or a longitude outside [-180, 180] cannot be drawn and usually means a
        // corrupted field. A 0/0 pair stays valid and means "no fix" downstream.
        if (numbers.TryGetValue("latitude", out double latitude)
            && latitude is < -90 or > 90)
        {
            return ParseResult.Fail(ParseError.FieldOutOfRange,
                $"Latitude {latitude.ToString(CultureInfo.InvariantCulture)} is outside [-90, 90].",
                raw, fields);
        }

        if (numbers.TryGetValue("longitude", out double longitude)
            && longitude is < -180 or > 180)
        {
            return ParseResult.Fail(ParseError.FieldOutOfRange,
                $"Longitude {longitude.ToString(CultureInfo.InvariantCulture)} is outside [-180, 180].",
                raw, fields);
        }

        if (Options.LegacyLengthValidation && !TryLegacyValidate(fields, out string legacyFailure))
            return ParseResult.Fail(ParseError.LegacyValidationFailed, legacyFailure, raw, fields);

        var container = new ContainerTelemetry
        {
            TeamId = teamId,
            MissionTime = ReadText(texts, "missionTime"),
            PacketCount = ReadInt(numbers, "packetCount"),
            PacketType = ReadText(texts, "packetType"),
            Mode = ReadText(texts, "mode"),
            Sp1Released = ReadText(texts, "sp1Released"),
            Sp2Released = ReadText(texts, "sp2Released"),
            Altitude = ReadDouble(numbers, "altitude"),
            Temperature = ReadDouble(numbers, "temperature"),
            Voltage = ReadDouble(numbers, "voltage"),
            GpsTime = ReadText(texts, "gpsTime"),
            Latitude = ReadDouble(numbers, "latitude"),
            Longitude = ReadDouble(numbers, "longitude"),
            GpsAltitude = ReadDouble(numbers, "gpsAltitude"),
            GpsSatellites = ReadInt(numbers, "gpsSatellites"),
            SoftwareState = ReadText(texts, "softwareState"),
            Sp1PacketCount = ReadInt(numbers, "sp1PacketCount"),
            Sp2PacketCount = ReadInt(numbers, "sp2PacketCount"),
            CmdEcho = ReadText(texts, "cmdEcho"),
            CustomFields = customContainer,
        };

        var packet = new TelemetryPacket
        {
            Container = container,
            Payloads = payloads,
            RawLine = raw,
            RawFields = fields,
            ReceivedAt = DateTimeOffset.UtcNow,
        };

        return ParseResult.Ok(packet, raw, fields);
    }

    /// <summary>
    /// Reads one schema-bound field: numbers are parsed and scaled into the canonical
    /// dictionary, text goes verbatim. The wire type is the binding's explicit kind
    /// (custom fields declare theirs in the profile) or the canonical kind for names
    /// the schema knows. Returns a failure result when a numeric field cannot be
    /// converted (message identical to the legacy parser).
    /// </summary>
    private static ParseResult? ReadField(
        string raw,
        IReadOnlyList<string> fields,
        SchemaField field,
        Dictionary<string, double> numbers,
        Dictionary<string, string> texts)
    {
        string value = fields[field.Index];

        switch (field.Kind ?? TelemetrySchema.KindOf(field.Name))
        {
            case FieldKind.Int:
                if (!TryInt(value, out int integer))
                    return Numeric(raw, fields, field.Index, value);

                double scaledInteger = integer * field.Scale;
                if (!double.IsFinite(scaledInteger))
                    return Numeric(raw, fields, field.Index, value);

                numbers[field.Name] = scaledInteger;
                break;

            case FieldKind.Double:
                if (!TryDouble(value, out double number))
                    return Numeric(raw, fields, field.Index, value);

                // Legacy quirk kept on purpose: rotation rate is displayed and stored
                // as an absolute value (base Form1.cs).
                if (string.Equals(field.Name, "rotationRate", StringComparison.Ordinal))
                    number = Math.Abs(number);

                double scaled = number * field.Scale;
                if (!double.IsFinite(scaled))
                    return Numeric(raw, fields, field.Index, value);

                numbers[field.Name] = scaled;
                break;

            default:
                texts[field.Name] = value;
                break;
        }

        return null;
    }

    private static int ReadInt(IReadOnlyDictionary<string, double> numbers, string name)
        => numbers.TryGetValue(name, out double value) ? (int)value : 0;

    private static double ReadDouble(IReadOnlyDictionary<string, double> numbers, string name)
        => numbers.TryGetValue(name, out double value) ? value : 0;

    private static string ReadText(IReadOnlyDictionary<string, string> texts, string name)
        => texts.TryGetValue(name, out string? value) ? value : string.Empty;

    /// <summary>
    /// Collects the non-canonical bindings of one block (the profile's custom fields)
    /// in wire order. Canonical names were already mapped onto the typed model
    /// properties; everything else rides along as <see cref="CustomFieldValue"/>.
    /// </summary>
    private static IReadOnlyList<CustomFieldValue> CollectCustom(
        IReadOnlyList<SchemaField> fields,
        IReadOnlyDictionary<string, double> numbers,
        IReadOnlyDictionary<string, string> texts,
        Func<string, bool> isCanonical)
    {
        List<CustomFieldValue>? custom = null;

        foreach (SchemaField field in fields)
        {
            if (isCanonical(field.Name))
                continue;

            custom ??= new List<CustomFieldValue>(fields.Count);

            // ReadField stored exactly one of the two (or the frame was rejected above).
            if (numbers.TryGetValue(field.Name, out double number))
            {
                custom.Add(new CustomFieldValue { Name = field.Name, IsNumeric = true, Number = number });
            }
            else if (texts.TryGetValue(field.Name, out string? text))
            {
                custom.Add(new CustomFieldValue { Name = field.Name, Text = text });
            }
        }

        return custom is null ? Array.Empty<CustomFieldValue>() : custom;
    }

    /// <summary>
    /// Byte-for-byte port of the legacy gate in base Form1.cs VerifyData. Note that it
    /// rejects frames the firmware happily emits (e.g. a 2-digit SP1 packet count such
    /// as "45"), which is why it is opt-in via <see cref="ParserOptions.LegacyLengthValidation"/>.
    /// The hard-coded "2722" team check is not reproduced here — use
    /// <see cref="ParserOptions.ExpectedTeamId"/> instead.
    /// </summary>
    private static bool TryLegacyValidate(string[] f, out string failure)
    {
        bool ok =
            f[0].Length == 4 && f[1].Length == 8 && f[2].Length == 4 &&
            f[3] == "C" && f[4].Length == 1 && f[5].Length == 1 && f[6].Length == 1 &&
            f[10].Length == 8 && f[11].Length == 7 && f[12].Length == 8 && f[14].Length <= 3 &&
            f[16].Length == 4 && f[17].Length == 4 &&
            f[19].Length == 4 && f[20].Length == 8 && f[21].Length == 4 &&
            f[26].Length == 4 && f[27].Length == 8 && f[28].Length == 4;

        failure = ok
            ? string.Empty
            : $"Legacy length gate failed (field 0='{f[0]}' len {f[0].Length}, " +
              $"2='{f[2]}' len {f[2].Length}, 11='{f[11]}' len {f[11].Length}, " +
              $"12='{f[12]}' len {f[12].Length}, 21='{f[21]}' len {f[21].Length}, " +
              $"28='{f[28]}' len {f[28].Length}).";
        return ok;
    }

    private static ParseResult Numeric(string raw, IReadOnlyList<string> fields, int index, string value)
        => ParseResult.Fail(ParseError.NumericError,
            $"Field {index} ('{value}') is not a valid number.", raw, fields);

    private static bool TryInt(string text, out int value)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

    private static bool TryDouble(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);

    private static string StripLineTerminators(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return string.Empty;

        int end = line.Length;
        while (end > 0 && (line[end - 1] == '\r' || line[end - 1] == '\n'))
            end--;

        int start = 0;
        while (start < end && (line[start] == '\r' || line[start] == '\n'))
            start++;

        return line.Substring(start, end - start);
    }

    /// <summary>True when any character lies outside 0x21..0x7E (space counts as a violation, as in the base regex).</summary>
    private static bool HasNonPrintableAscii(string text)
    {
        foreach (char c in text)
        {
            if (c < '!' || c > '~')
                return true;
        }

        return false;
    }
}
