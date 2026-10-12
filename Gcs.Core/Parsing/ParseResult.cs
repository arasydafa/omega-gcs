 using Gcs.Core.Models;

namespace Gcs.Core.Parsing;

/// <summary>
/// Outcome of a single <see cref="TelemetryParser.Parse"/> call. Malformed input never
/// throws: it returns <see cref="Success"/> == false with a reason.
/// </summary>
public sealed record ParseResult
{
    public bool Success { get; private init; }

    public TelemetryPacket? Packet { get; private init; }

    /// <summary>The input line, line terminators removed. Always populated.</summary>
    public string RawLine { get; private init; } = string.Empty;

    /// <summary>Fields after envelope stripping. Null when the frame died before splitting.</summary>
    public IReadOnlyList<string>? Fields { get; private init; }

    public ParseError Error { get; private init; } = ParseError.None;

    public string? Message { get; private init; }

    public static ParseResult Ok(TelemetryPacket packet, string rawLine, IReadOnlyList<string> fields) => new()
    {
        Success = true,
        Packet = packet,
        RawLine = rawLine,
        Fields = fields,
    };

    public static ParseResult Fail(ParseError error, string message, string rawLine, IReadOnlyList<string>? fields = null) => new()
    {
        Success = false,
        RawLine = rawLine,
        Fields = fields,
        Error = error,
        Message = message,
    };
}
