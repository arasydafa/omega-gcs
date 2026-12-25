namespace Gcs.Core.Models;

/// <summary>One named value of a stream frame, exactly as it came off the wire.</summary>
public sealed record StreamValue(string Name, string Text, string Unit, double? Number);
