using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Gcs.Core.Storage;

namespace Gcs.Logging;

/// <summary>Where the flight logs live and which team they belong to.</summary>
public sealed record CsvLogOptions
{
    /// <summary>Writable log folder; created on demand (never the install directory).</summary>
    public string Directory { get; init; } = GcsDataPaths.LogDataDirectory;

    /// <summary>Owning team; null names the files after the session stamp instead.</summary>
    public int? TeamId { get; init; }

    /// <summary>
    /// Stable session stamp (yyyyMMdd_HHmmss) used in the file names when no team is
    /// configured, so every log of one session shares one prefix.
    /// </summary>
    public string SessionId { get; init; }
        = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);

    /// <summary>Base GUI wrote Windows-1252; keep byte compatibility with existing files.</summary>
    [JsonIgnore]
    public Encoding Encoding { get; init; } = Cp1252.Instance;

    /// <summary>How many payload logs the mission profile declares (0..N);
    /// <see cref="TelemetryCsvLogger.StartAll"/> / StopAll follow it.</summary>
    public int PayloadCount { get; init; } = 2;

    public string FilePath(CsvLogKind kind) => Path.Combine(Directory, FileName(kind));

    public string FileName(CsvLogKind kind)
        => kind.IsContainer
            ? $"FLIGHT_{FilePrefix}_C.csv"
            : $"FLIGHT_{FilePrefix}_SP{kind.PayloadIndex + 1}.csv";

    /// <summary>
    /// Payload sibling of a container log file name, so an imported FLIGHT_2722_C.csv
    /// can join its FLIGHT_2722_SP1.csv / _SP2.csv in the same folder. Null when the
    /// name does not follow the container pattern.
    /// </summary>
    public static string? PayloadFileName(string containerFileName, int payloadIndex)
    {
        const string suffix = "_C.csv";
        if (payloadIndex < 0 || !containerFileName.EndsWith(suffix, StringComparison.Ordinal))
            return null;

        return containerFileName[..^suffix.Length]
            + "_SP"
            + (payloadIndex + 1).ToString(CultureInfo.InvariantCulture)
            + ".csv";
    }

    private string FilePrefix
        => TeamId is int team ? team.ToString(CultureInfo.InvariantCulture) : SessionId;
}
