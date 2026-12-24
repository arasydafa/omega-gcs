namespace Gcs.Core.Parsing;

/// <summary>Why a frame was dropped. Every value except <see cref="None"/> increments the reject counters.</summary>
public enum ParseError
{
    None = 0,
    Empty,
    NonPrintable,
    EnvelopeMissing,
    FieldCountMismatch,
    NumericError,
    TeamIdMismatch,
    LegacyValidationFailed,
    FieldOutOfRange,
    ChecksumMismatch,
    UnknownStream,
}
