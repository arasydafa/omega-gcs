namespace Gcs.Core.Models;

/// <summary>
/// One profile-declared custom field value carried alongside a frame: anything the
/// mission profile binds beyond the canonical container/payload models (extra firmware
/// columns). Numeric values are already scaled to canonical units, text is verbatim.
/// </summary>
public sealed record CustomFieldValue
{
    /// <summary>Wire field name from the profile, e.g. "fuelTemp".</summary>
    public string Name { get; init; } = string.Empty;

    /// <summary>True for int/double fields; false for text fields.</summary>
    public bool IsNumeric { get; init; }

    /// <summary>Value of a numeric field (valid when <see cref="IsNumeric"/>).</summary>
    public double Number { get; init; }

    /// <summary>Verbatim value of a text field (valid when not <see cref="IsNumeric"/>).</summary>
    public string Text { get; init; } = string.Empty;
}
