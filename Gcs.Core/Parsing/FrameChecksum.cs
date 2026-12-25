using System.Globalization;
using System.Text;

namespace Gcs.Core.Parsing;

/// <summary>
/// Optional per-profile frame checksum. The legacy reference wire has none; a mission
/// that appends a checksum field can enable validation without any code change.
/// </summary>
public sealed record ChecksumProfile
{
    /// <summary>One of xor8, sum8, crc16-ccitt or crc32.</summary>
    public string Kind { get; init; } = string.Empty;

    /// <summary>Absolute zero-based index of the checksum field.</summary>
    public int FieldIndex { get; init; } = -1;

    /// <summary>
    /// The checksum is the last column, whatever the frame length. For profiles whose
    /// streams differ in length; <see cref="FieldIndex"/> is then ignored.
    /// </summary>
    public bool LastField { get; init; }

    /// <summary>
    /// "fields" (default) hashes every field except the checksum itself; "prefix"
    /// hashes only the fields before the checksum (the common trailing-checksum case).
    /// </summary>
    public string Scope { get; init; } = FrameChecksum.ScopeFields;

    /// <summary>"hex" (default) or "decimal".</summary>
    public string Format { get; init; } = FrameChecksum.FormatHex;
}

/// <summary>
/// Protocol-agnostic frame checksum maths. Validation is opt-in through
/// <see cref="ChecksumProfile"/>; a profile without one keeps the legacy behaviour.
/// </summary>
public static class FrameChecksum
{
    public const string ScopeFields = "fields";
    public const string ScopePrefix = "prefix";
    public const string FormatHex = "hex";
    public const string FormatDecimal = "decimal";

    /// <summary>True when the profile names an algorithm this build implements.</summary>
    public static bool IsKnownKind(string? kind) => ParseKind(kind) is not null;

    /// <summary>
    /// Validates the profile declaration itself. <paramref name="fieldCount"/> may be 0
    /// when the wire profile does not pin an exact length; only the index sign is checked.
    /// </summary>
    public static string? ValidateSpec(ChecksumProfile? spec, int fieldCount = 0)
    {
        if (spec is null)
            return null;

        if (!IsKnownKind(spec.Kind))
            return $"Unknown checksum kind '{spec.Kind}'; use xor8, sum8, crc16-ccitt or crc32.";

        if (!spec.LastField && spec.FieldIndex < 0)
            return "Checksum field index must be zero or greater.";

        if (!spec.LastField && fieldCount > 0 && spec.FieldIndex >= fieldCount)
            return $"Checksum field index {spec.FieldIndex} is outside a {fieldCount}-field frame.";

        string scope = spec.Scope?.Trim().ToLowerInvariant() ?? string.Empty;
        if (scope is not (ScopeFields or ScopePrefix))
            return $"Unknown checksum scope '{spec.Scope}'; use '{ScopeFields}' or '{ScopePrefix}'.";

        string format = spec.Format?.Trim().ToLowerInvariant() ?? string.Empty;
        if (format is not (FormatHex or FormatDecimal))
            return $"Unknown checksum format '{spec.Format}'; use '{FormatHex}' or '{FormatDecimal}'.";

        return null;
    }

    /// <summary>
    /// Checks one split frame. Returns null when the checksum matches, otherwise a
    /// human-readable reason the frame must be rejected.
    /// </summary>
    public static string? Validate(
        IReadOnlyList<string> fields,
        char delimiter,
        ChecksumProfile spec)
    {
        if (spec.LastField)
            spec = spec with { FieldIndex = fields.Count - 1, LastField = false };

        string? specError = ValidateSpec(spec, fields.Count);
        if (specError is not null)
            return specError;

        string expectedText = fields[spec.FieldIndex].Trim();
        if (expectedText.Length == 0)
            return "Checksum field is empty.";

        string payload = string.Equals(spec.Scope?.Trim(), ScopePrefix, StringComparison.OrdinalIgnoreCase)
            ? string.Join(delimiter, fields.Take(spec.FieldIndex))
            : string.Join(delimiter, fields.Where((_, index) => index != spec.FieldIndex));

        uint actual = Compute(spec.Kind, payload);

        if (!TryParseExpected(expectedText, spec.Format, out uint expected))
            return $"Checksum '{expectedText}' is not a valid {spec.Format} value.";

        if (expected != actual)
        {
            return string.Create(
                CultureInfo.InvariantCulture,
                $"Checksum mismatch: frame says 0x{expected:X}, calculated 0x{actual:X}.");
        }

        return null;
    }

    /// <summary>Calculates the checksum of a UTF-8 payload. Public for profile tooling/tests.</summary>
    public static uint Compute(string kind, string payload)
    {
        ChecksumAlgorithm? algorithm = ParseKind(kind);
        if (algorithm is null)
            throw new ArgumentException($"Unknown checksum kind '{kind}'.", nameof(kind));

        byte[] bytes = Encoding.UTF8.GetBytes(payload ?? string.Empty);

        return algorithm switch
        {
            ChecksumAlgorithm.Xor8 => Xor8(bytes),
            ChecksumAlgorithm.Sum8 => Sum8(bytes),
            ChecksumAlgorithm.Crc16Ccitt => Crc16Ccitt(bytes),
            ChecksumAlgorithm.Crc32 => Crc32(bytes),
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
    }

    private static bool TryParseExpected(string? text, string? format, out uint value)
    {
        if (string.Equals(format?.Trim(), FormatDecimal, StringComparison.OrdinalIgnoreCase))
            return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

        string hex = text?.StartsWith("0x", StringComparison.OrdinalIgnoreCase) == true
            ? text[2..]
            : text ?? string.Empty;
        return uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }

    private static ChecksumAlgorithm? ParseKind(string? kind)
    {
        string normalized = (kind ?? string.Empty)
            .Trim()
            .ToLowerInvariant()
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace(" ", string.Empty, StringComparison.Ordinal);

        return normalized switch
        {
            "xor8" => ChecksumAlgorithm.Xor8,
            "sum8" => ChecksumAlgorithm.Sum8,
            "crc16" or "crc16ccitt" or "crc16ccittfalse" or "ccitt16" => ChecksumAlgorithm.Crc16Ccitt,
            "crc32" or "crc32ieee" => ChecksumAlgorithm.Crc32,
            _ => null,
        };
    }

    private static uint Xor8(byte[] bytes)
    {
        byte value = 0;
        foreach (byte b in bytes)
            value ^= b;
        return value;
    }

    private static uint Sum8(byte[] bytes)
    {
        byte value = 0;
        foreach (byte b in bytes)
            value = unchecked((byte)(value + b));
        return value;
    }

    private static uint Crc16Ccitt(byte[] bytes)
    {
        ushort crc = 0xFFFF;
        foreach (byte b in bytes)
        {
            crc ^= (ushort)(b << 8);
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 0x8000) != 0
                    ? (ushort)((crc << 1) ^ 0x1021)
                    : (ushort)(crc << 1);
            }
        }

        return crc;
    }

    private static uint Crc32(byte[] bytes)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in bytes)
        {
            crc ^= b;
            for (int bit = 0; bit < 8; bit++)
            {
                crc = (crc & 1) != 0
                    ? (crc >> 1) ^ 0xEDB88320
                    : crc >> 1;
            }
        }

        return ~crc;
    }

    private enum ChecksumAlgorithm
    {
        Xor8,
        Sum8,
        Crc16Ccitt,
        Crc32,
    }
}
