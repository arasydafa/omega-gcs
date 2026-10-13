using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Gcs.Logging;

/// <summary>Where the flight logs live and which team they belong to.</summary>
public sealed record CsvLogOptions
{
    /// <summary>Log folder; created on demand. Base GUI used &lt;app&gt;\LogDataFile.</summary>
    public string Directory { get; init; } = Path.Combine(AppContext.BaseDirectory, "LogDataFile");

    /// <summary>Owning team; null names the files after the session stamp instead.</summary>
    public int? TeamId { get; init; }

    /// <summary>
    /// Stable session stamp (yyyyMMdd_HHmmss) used in the file names when no team is
    /// configured, so all three logs of one session share one prefix.
    /// </summary>
    public string SessionId { get; init; }
        = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

    /// <summary>Base GUI wrote Windows-1252; keep byte compatibility with existing files.</summary>
    [JsonIgnore]
    public Encoding Encoding { get; init; } = Cp1252.Instance;

    public string FilePath(CsvLogKind kind) => Path.Combine(Directory, FileName(kind));

    public string FileName(CsvLogKind kind) => kind switch
    {
        CsvLogKind.Container => $"FLIGHT_{FilePrefix}_C.csv",
        CsvLogKind.Payload1 => $"FLIGHT_{FilePrefix}_SP1.csv",
        CsvLogKind.Payload2 => $"FLIGHT_{FilePrefix}_SP2.csv",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    private string FilePrefix
        => TeamId is int team ? team.ToString(CultureInfo.InvariantCulture) : SessionId;
}
