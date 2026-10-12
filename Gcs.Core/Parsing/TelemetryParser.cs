using System.Collections.Concurrent;
using System.Globalization;
using Gcs.Core.Models;

namespace Gcs.Core.Parsing;

/// <summary>
/// Splitter / validator for the CanSat telemetry line format.
///
/// Field layout comes from the reference firmware (Data_Dummy_GUI_Bamantara.ino) and the
/// legacy WinForms parser (Form1.cs CheckTelemetryData), with two deliberate corrections:
/// the container latitude/longitude are taken from split[11]/split[12] (the legacy GUI
/// never assigned them, so its map marker stayed at 0,0), and everything numeric is
/// converted with the invariant culture.
///
/// The parser is stateless apart from the accept/reject counters, and never throws for
/// malformed input: bad frames are dropped and counted.
/// </summary>
public sealed class TelemetryParser
{
    public const int CanonicalFieldCount = 33;

    // Container field indices.
    private const int IdxTeamId = 0;
    private const int IdxMissionTime = 1;
    private const int IdxPacketCount = 2;
    private const int IdxPacketType = 3;
    private const int IdxMode = 4;
    private const int IdxSp1Released = 5;
    private const int IdxSp2Released = 6;
    private const int IdxAltitude = 7;
    private const int IdxTemperature = 8;
    private const int IdxVoltage = 9;
    private const int IdxGpsTime = 10;
    private const int IdxLatitude = 11;
    private const int IdxLongitude = 12;
    private const int IdxGpsAltitude = 13;
    private const int IdxGpsSatellites = 14;
    private const int IdxSoftwareState = 15;
    private const int IdxSp1PacketCount = 16;
    private const int IdxSp2PacketCount = 17;
    private const int IdxCmdEcho = 18;

    // Payload field offsets (7 fields each).
    private const int Sp1Base = 19;
    private const int Sp2Base = 26;
    private const int PayloadFieldCount = 7;
    private const int PayloadIdxTeamId = 0;
    private const int PayloadIdxMissionTime = 1;
    private const int PayloadIdxPacketCount = 2;
    private const int PayloadIdxPacketType = 3;
    private const int PayloadIdxAltitude = 4;
    private const int PayloadIdxTemperature = 5;
    private const int PayloadIdxRotationRate = 6;

    private readonly ConcurrentDictionary<ParseError, long> _rejectedByError = new();

    private long _received;
    private long _accepted;
    private long _rejected;

    public TelemetryParser(ParserOptions? options = null)
        => Options = options ?? ParserOptions.Default;

    public ParserOptions Options { get; }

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
        else if (headerPresent != footerPresent)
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

        if (fields.Length <= Sp2Base + PayloadFieldCount - 1)
            return ParseResult.Fail(ParseError.FieldCountMismatch,
                $"Frame has only {fields.Length} fields; payload 2 is incomplete.", raw, fields);

        if (!TryInt(fields[IdxTeamId], out int teamId))
            return Numeric(raw, fields, IdxTeamId, fields[IdxTeamId]);
        if (!TryDouble(fields[IdxAltitude], out double altitude))
            return Numeric(raw, fields, IdxAltitude, fields[IdxAltitude]);
        if (!TryDouble(fields[IdxTemperature], out double temperature))
            return Numeric(raw, fields, IdxTemperature, fields[IdxTemperature]);
        if (!TryDouble(fields[IdxVoltage], out double voltage))
            return Numeric(raw, fields, IdxVoltage, fields[IdxVoltage]);
        if (!TryDouble(fields[IdxLatitude], out double latitude))
            return Numeric(raw, fields, IdxLatitude, fields[IdxLatitude]);
        if (!TryDouble(fields[IdxLongitude], out double longitude))
            return Numeric(raw, fields, IdxLongitude, fields[IdxLongitude]);
        if (!TryDouble(fields[IdxGpsAltitude], out double gpsAltitude))
            return Numeric(raw, fields, IdxGpsAltitude, fields[IdxGpsAltitude]);
        if (!TryInt(fields[IdxGpsSatellites], out int gpsSatellites))
            return Numeric(raw, fields, IdxGpsSatellites, fields[IdxGpsSatellites]);
        if (!TryInt(fields[IdxPacketCount], out int packetCount))
            return Numeric(raw, fields, IdxPacketCount, fields[IdxPacketCount]);
        if (!TryInt(fields[IdxSp1PacketCount], out int sp1PacketCount))
            return Numeric(raw, fields, IdxSp1PacketCount, fields[IdxSp1PacketCount]);
        if (!TryInt(fields[IdxSp2PacketCount], out int sp2PacketCount))
            return Numeric(raw, fields, IdxSp2PacketCount, fields[IdxSp2PacketCount]);

        if (!TryParsePayload(fields, Sp1Base, out PayloadTelemetry? sp1, out int sp1BadIndex))
            return Numeric(raw, fields, sp1BadIndex, fields[sp1BadIndex]);
        if (!TryParsePayload(fields, Sp2Base, out PayloadTelemetry? sp2, out int sp2BadIndex))
            return Numeric(raw, fields, sp2BadIndex, fields[sp2BadIndex]);

        if (Options.ExpectedTeamId is int expected && teamId != expected)
            return ParseResult.Fail(ParseError.TeamIdMismatch,
                $"TeamId {teamId} does not match expected {expected}.", raw, fields);

        if (Options.LegacyLengthValidation && !TryLegacyValidate(fields, out string legacyFailure))
            return ParseResult.Fail(ParseError.LegacyValidationFailed, legacyFailure, raw, fields);

        var container = new ContainerTelemetry
        {
            TeamId = teamId,
            MissionTime = fields[IdxMissionTime],
            PacketCount = packetCount,
            PacketType = fields[IdxPacketType],
            Mode = fields[IdxMode],
            Sp1Released = fields[IdxSp1Released],
            Sp2Released = fields[IdxSp2Released],
            Altitude = altitude,
            Temperature = temperature,
            Voltage = voltage,
            GpsTime = fields[IdxGpsTime],
            Latitude = latitude,
            Longitude = longitude,
            GpsAltitude = gpsAltitude,
            GpsSatellites = gpsSatellites,
            SoftwareState = fields[IdxSoftwareState],
            Sp1PacketCount = sp1PacketCount,
            Sp2PacketCount = sp2PacketCount,
            CmdEcho = fields[IdxCmdEcho],
        };

        var packet = new TelemetryPacket
        {
            Container = container,
            Sp1 = sp1!,
            Sp2 = sp2!,
            RawLine = raw,
            RawFields = fields,
            ReceivedAt = DateTimeOffset.UtcNow,
        };

        return ParseResult.Ok(packet, raw, fields);
    }

    private static bool TryParsePayload(
        string[] fields,
        int baseIndex,
        out PayloadTelemetry? payload,
        out int badIndex)
    {
        payload = null;
        badIndex = -1;

        static bool Fail(int index, out int badIndex)
        {
            badIndex = index;
            return false;
        }

        if (!TryInt(fields[baseIndex + PayloadIdxTeamId], out int teamId))
            return Fail(baseIndex + PayloadIdxTeamId, out badIndex);
        if (!TryInt(fields[baseIndex + PayloadIdxPacketCount], out int packetCount))
            return Fail(baseIndex + PayloadIdxPacketCount, out badIndex);
        if (!TryDouble(fields[baseIndex + PayloadIdxAltitude], out double altitude))
            return Fail(baseIndex + PayloadIdxAltitude, out badIndex);
        if (!TryDouble(fields[baseIndex + PayloadIdxTemperature], out double temperature))
            return Fail(baseIndex + PayloadIdxTemperature, out badIndex);
        if (!TryDouble(fields[baseIndex + PayloadIdxRotationRate], out double rotationRate))
            return Fail(baseIndex + PayloadIdxRotationRate, out badIndex);

        payload = new PayloadTelemetry
        {
            TeamId = teamId,
            MissionTime = fields[baseIndex + PayloadIdxMissionTime],
            PacketCount = packetCount,
            PacketType = fields[baseIndex + PayloadIdxPacketType],
            Altitude = altitude,
            Temperature = temperature,
            RotationRate = Math.Abs(rotationRate),
        };
        return true;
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
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);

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
