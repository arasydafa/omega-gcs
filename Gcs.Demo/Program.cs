using System.Text.Json;
using System.Text.Json.Serialization;
using Gcs.Core.Parsing;
using Gcs.Logging;
using Gcs.Transport.Mqtt;
using Gcs.Transport.Serial;

// Omega GCS — LANGKAH 1 console demo.
//
// Reads telemetry lines out of the reference firmware sketch
// (Data_Dummy_GUI_Bamantara.ino from the read-only base repo), runs them through
// Gcs.Core.TelemetryParser and prints the first frame's Container / payload
// fields as JSON. Lines that do not parse (source code, CSV headers, damaged
// frames) are dropped and counted.
//
//   dotnet run --project Gcs.Demo            -> default .ino path
//   dotnet run --project Gcs.Demo -- <file>  -> any .ino or plain CSV dump

const int MaxScanLines = 500;
const string DefaultInoPath =
    @"D:\Code\Team\GUI-Bamantara-EEPISAT-G02\Data_Dummy_GUI_Bamantara.ino";

// Byte-for-byte copy of Data_Dummy_GUI_Bamantara.ino line 8.
const string EmbeddedSampleLine =
    "2722,15:00:10,0100,C,F,N,N,380,29.5,1.06,03:00:10,-7.2802,112.7831,62.8,6," +
    "SP2Release,0045,0020,SP2XON,2722,15:00:10,45,SP1,435,29.7,37," +
    "2722,15:00:10,20,SP2,400,30,35";

JsonSerializerOptions serializerOptions = new()
{
    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    WriteIndented = true,
};

string path = args.Length > 0 ? args[0] : DefaultInoPath;
string source;
var parser = new TelemetryParser();

ParseResult? result;
if (File.Exists(path))
{
    source = path;
    result = FindFirstParseableLine(path, parser);
}
else
{
    source = $"(fallback: {path} not found)";
    result = parser.Parse(EmbeddedSampleLine);
    Console.Error.WriteLine($"warning: file not found, using the embedded sample line: {path}");
}

Console.WriteLine("== Source ==");
Console.WriteLine(source);
Console.WriteLine();

if (result is not null)
{
    Console.WriteLine("== Raw line ==");
    Console.WriteLine(result.RawLine);
    Console.WriteLine();
}

Console.WriteLine("== Parse stats ==");
Console.WriteLine($"received : {parser.ReceivedCount}");
Console.WriteLine($"accepted : {parser.AcceptedCount}");
Console.WriteLine($"rejected : {parser.RejectedCount}");
foreach (var entry in parser.RejectedByError.OrderBy(static pair => pair.Key))
    Console.WriteLine($"  - {entry.Key}: {entry.Value}");
Console.WriteLine();

if (result is null || !result.Success)
{
    Console.Error.WriteLine(result is null
        ? "error: no parseable telemetry line found in the file."
        : $"error: parse failed ({result.Error}): {result.Message}");
    return 1;
}

var packet = result.Packet!;
Console.WriteLine("== JSON ==");
Console.WriteLine(JsonSerializer.Serialize(new
{
    source,
    rawLine = result.RawLine,
    fieldCount = packet.RawFields.Count,
    container = packet.Container,
    payloads = packet.Payloads,
}, serializerOptions));
Console.WriteLine();

// LANGKAH 2: the same frame through the legacy-compatible CSV logs (container + N).
var csvOptions = new CsvLogOptions
{
    Directory = Path.Combine(AppContext.BaseDirectory, "LogDataFile"),
    TeamId = packet.Container.TeamId,
};

foreach (CsvLogKind kind in AllKinds(csvOptions))
{
    string csvPath = csvOptions.FilePath(kind);
    if (File.Exists(csvPath))
        File.Delete(csvPath);
}

using (var logger = new TelemetryCsvLogger(csvOptions))
{
    logger.StartAll();
    logger.Write(packet);

    Console.WriteLine("== CSV log ==");
    foreach (CsvLogKind kind in AllKinds(csvOptions))
        Console.WriteLine($"{kind,-9} rows={logger.RowsWritten(kind)}  {logger.FilePath(kind)}");
    Console.WriteLine();
}

// The logger has closed the files by now, so they can be read back normally.
Console.WriteLine("-- FLIGHT_" + csvOptions.TeamId + "_C.csv --");
Console.Write(File.ReadAllText(csvOptions.FilePath(CsvLogKind.Container), csvOptions.Encoding));
Console.WriteLine();
Console.WriteLine();

// LANGKAH 2: transport surfaces (no hardware or broker touched — nothing is opened).
Console.WriteLine("== Serial ==");
using (var serial = new SerialTelemetrySource())
{
    string[] ports = serial.RefreshPorts().ToArray();
    Console.WriteLine($"ports    : {(ports.Length == 0 ? "(none)" : string.Join(", ", ports))}");
    Console.WriteLine($"baud     : {string.Join(", ", SerialPortOptions.StandardBaudRates)}");
    Console.WriteLine($"newLine  : {Escape(new SerialPortOptions().NewLine)}");
    Console.WriteLine($"send n/c : {serial.Send("#CMD,2722,CX,ON~")}  ({serial.LastError})");
}

Console.WriteLine();
Console.WriteLine("== MQTT ==");
var mqtt = new MqttOptions { Enabled = false, TeamId = 2722, Host = "broker.example.com" };
Console.WriteLine($"topic    : {mqtt.Topic}");
Console.WriteLine($"client   : {mqtt.EffectiveClientId}");
Console.WriteLine($"enabled  : {mqtt.Enabled} (publishing is off until settings turn it on)");
Console.WriteLine($"settings : {mqtt.ToJson().Replace("\n", "\n           ")}");

Console.WriteLine();

// Smoke check: damaged frames are dropped and counted, never thrown.
var probe = new TelemetryParser();
probe.Parse(EmbeddedSampleLine);
probe.Parse("2722,15:00:10");
probe.Parse(EmbeddedSampleLine + "~");
Console.WriteLine("== Error-counter smoke check ==");
Console.WriteLine($"received : {probe.ReceivedCount}  accepted : {probe.AcceptedCount}  rejected : {probe.RejectedCount}");
foreach (var entry in probe.RejectedByError.OrderBy(static pair => pair.Key))
    Console.WriteLine($"  - {entry.Key}: {entry.Value}");

return 0;

/// <summary>The configured log streams: container first, then one per declared payload.</summary>
static IEnumerable<CsvLogKind> AllKinds(CsvLogOptions options)
{
    yield return CsvLogKind.Container;

    for (int i = 0; i < options.PayloadCount; i++)
        yield return CsvLogKind.Payload(i);
}

/// <summary>
/// Returns the first frame of the file that parses. The shared parser keeps the
/// counters, so the printed stats describe the whole scan.
/// </summary>
static ParseResult? FindFirstParseableLine(string filePath, TelemetryParser parser)
{
    int scanned = 0;

    foreach (string line in File.ReadLines(filePath))
    {
        if (++scanned > MaxScanLines)
            break;

        // Firmware source lines keep their payload inside quotes; CSV dumps are used as-is.
        string candidate = ExtractQuotedPayload(line) ?? line;
        ParseResult result = parser.Parse(candidate);
        if (result.Success)
            return result;
    }

    return null;
}

/// <summary>Pulls the string literal out of e.g. <c>Serial.print("2722,...");</c>.</summary>
static string? ExtractQuotedPayload(string line)
{
    int first = line.IndexOf('"');
    int last = line.LastIndexOf('"');
    if (first < 0 || last <= first)
        return null;

    string payload = line[(first + 1)..last];

    // The sketch writes the terminator as the C escapes \n \r (four literal characters
    // in the source file); the device puts real 0x0A 0x0D bytes on the wire.
    if (payload.EndsWith("\\n\\r", StringComparison.Ordinal))
        return payload[..^4] + "\n\r";
    if (payload.EndsWith("\\r\\n", StringComparison.Ordinal))
        return payload[..^4] + "\r\n";

    return payload;
}

/// <summary>Makes control characters visible for the console report.</summary>
static string Escape(string value) => value.Replace("\r", "\\r").Replace("\n", "\\n");
