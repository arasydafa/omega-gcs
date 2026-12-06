namespace Gcs.Core.Parsing;

/// <summary>
/// Tuning knobs for <see cref="TelemetryParser"/>. Immutable: create a modified
/// copy with <c>with { ... }</c>.
/// </summary>
public sealed record ParserOptions
{
    /// <summary>Leading frame marker. May be empty (no header) or multi-character.</summary>
    public string Header { get; init; } = "#";

    /// <summary>Trailing frame marker. May be empty (no footer) or multi-character.</summary>
    public string Footer { get; init; } = "~";

    public FieldDelimiter Delimiter { get; init; } = FieldDelimiter.Comma;

    /// <summary>
    /// When false (default) a frame is accepted with or without its envelope, but a
    /// half-envelope (header without footer, or footer without header) is rejected.
    /// When true the envelope must be present in full.
    /// </summary>
    public bool StrictEnvelope { get; init; }

    /// <summary>Characters stripped from the first/last field once the envelope is gone.</summary>
    public char[] TrimChars { get; init; } = ['#', '~'];

    /// <summary>Expected field count; 0 disables the length gate.</summary>
    public int RequireFieldCount { get; init; } = 33;

    /// <summary>When set, the container TeamId must match or the frame is dropped.</summary>
    public int? ExpectedTeamId { get; init; }

    /// <summary>
    /// Replays the legacy length checks from base Form1.cs VerifyData (strict per-field
    /// lengths such as lat == 7 chars). Off by default: those checks reject valid frames
    /// (for example a 2-digit SP1 packet count) and hard-code a single team.
    /// </summary>
    public bool LegacyLengthValidation { get; init; }

    /// <summary>
    /// Rejects any character outside printable ASCII (!-~), matching the legacy
    /// regex gate in base Form1.cs.
    /// </summary>
    public bool RejectNonPrintable { get; init; } = true;

    /// <summary>
    /// Optional frame checksum. Null keeps the legacy wire untouched; a profile can
    /// declare an algorithm and field index when its firmware emits one.
    /// </summary>
    public ChecksumProfile? Checksum { get; init; }

    public static ParserOptions Default { get; } = new();
}
