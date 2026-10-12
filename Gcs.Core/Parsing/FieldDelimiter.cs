namespace Gcs.Core.Parsing;

/// <summary>
/// Field separators accepted by the parser.
///
/// Colon (":") is deliberately not offered: mission/GPS timestamps such as
/// "15:00:10" contain colons, so a colon separator would shatter a valid frame
/// into more than the canonical 33 fields and every real packet would be dropped.
/// </summary>
public enum FieldDelimiter
{
    Comma = ',',
    Semicolon = ';',
    Pipe = '|',
}
