using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gcs.Logging;

/// <summary>Where the flight logs live and which team they belong to.</summary>
public sealed record CsvLogOptions
{
    /// <summary>Log folder; created on demand. Base GUI used &lt;app&gt;\LogDataFile.</summary>
    public string Directory { get; init; } = Path.Combine(AppContext.BaseDirectory, "LogDataFile");

    public int TeamId { get; init; } = 2722;

    /// <summary>Base GUI wrote Windows-1252; keep byte compatibility with existing files.</summary>
    [JsonIgnore]
    public Encoding Encoding { get; init; } = Cp1252.Instance;

    public string FilePath(CsvLogKind kind) => Path.Combine(Directory, FileName(kind));

    public string FileName(CsvLogKind kind) => kind switch
    {
        CsvLogKind.Container => $"FLIGHT_{TeamId}_C.csv",
        CsvLogKind.Payload1 => $"FLIGHT_{TeamId}_SP1.csv",
        CsvLogKind.Payload2 => $"FLIGHT_{TeamId}_SP2.csv",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
