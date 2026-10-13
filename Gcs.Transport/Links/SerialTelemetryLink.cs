using Gcs.Transport.Serial;

namespace Gcs.Transport.Links;

/// <summary>
/// Adapts the existing serial source into the <see cref="ITelemetryLink"/> contract, so
/// the link-agnostic pipeline above can treat a COM port exactly like TCP or UDP.
/// The source itself stays owned by the caller (the serial settings screen keeps using
/// it directly for port scanning); disposing the adapter only unhooks it.
/// </summary>
public sealed class SerialTelemetryLink : ITelemetryLink
{
    private readonly ISerialTelemetrySource _source;
    private readonly SerialPortOptions _options;

    public SerialTelemetryLink(ISerialTelemetrySource source, SerialPortOptions options)
    {
        _source = source;
        _options = options;
        _source.LineReceived += OnLine;
        _source.Faulted += OnFault;
    }

    public string Kind => "serial";

    public string Description => _source.ActivePortName is string port
        ? $"{port} @ {_options.BaudRate}"
        : "serial (closed)";

    public LinkHealth Health => _source.IsConnected ? LinkHealth.Up : LinkHealth.Down;

    public bool IsConnected => _source.IsConnected;

    public string? LastError => _source.LastError;

    public event EventHandler<string>? LineReceived;

    public event EventHandler<string>? Faulted;

    public bool Open() => _source.Connect(_options);

    public bool Close()
    {
        _source.Disconnect();
        return true;
    }

    public bool Send(string data) => _source.Send(data);

    public void Dispose()
    {
        _source.LineReceived -= OnLine;
        _source.Faulted -= OnFault;
    }

    private void OnLine(object? sender, string line)
        => LineReceived?.Invoke(this, line);

    private void OnFault(object? sender, string message)
        => Faulted?.Invoke(this, message);
}
