namespace Gcs.Logging;

/// <summary>
/// One CSV stream the GCS writes: the container log (always present — the container is
/// the mandatory topology member) or the log of the payload at a zero-based index.
///
/// A value type instead of an enum so a mission profile can declare any number of
/// payloads (0..N); file names stay the legacy FLIGHT_&lt;team&gt;_C / _SP1 / _SP2 shape
/// with SP&lt;n+1&gt; for every payload.
/// </summary>
public readonly record struct CsvLogKind
{
    private readonly int? _payloadIndex;

    private CsvLogKind(int? payloadIndex) => _payloadIndex = payloadIndex;

    /// <summary>FLIGHT_&lt;team&gt;_C.csv — the container frame.</summary>
    public static CsvLogKind Container { get; } = new(null);

    /// <summary>FLIGHT_&lt;team&gt;_SP&lt;index+1&gt;.csv — the payload at zero-based <paramref name="index"/>.</summary>
    public static CsvLogKind Payload(int index)
        => index >= 0
            ? new CsvLogKind(index)
            : throw new ArgumentOutOfRangeException(nameof(index), index, "Payload index must be non-negative.");

    /// <summary>True for the container log.</summary>
    public bool IsContainer => _payloadIndex is null;

    /// <summary>Zero-based payload index; -1 for the container log.</summary>
    public int PayloadIndex => _payloadIndex ?? -1;

    /// <summary>Human name for status messages: "Container" / "Payload 1" / "Payload 2" / ...</summary>
    public override string ToString()
        => IsContainer ? "Container" : $"Payload {PayloadIndex + 1}";
}
