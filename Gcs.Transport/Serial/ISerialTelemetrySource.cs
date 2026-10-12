namespace Gcs.Transport.Serial;

/// <summary>
/// A source of raw telemetry lines (serial in this build; simulation plugs into the same
/// idea later). The event fires on a thread-pool thread — marshalling to the UI is the
/// subscriber's job, never the transport's.
/// </summary>
public interface ISerialTelemetrySource : IDisposable
{
    /// <summary>One telemetry frame, line terminators already removed by the port.</summary>
    event EventHandler<string>? LineReceived;

    /// <summary>Raised instead of throwing when reading or connecting fails.</summary>
    event EventHandler<string>? Faulted;

    bool IsConnected { get; }

    string? ActivePortName { get; }

    /// <summary>Last failure message, or null when the last operation succeeded.</summary>
    string? LastError { get; }

    /// <summary>Rescans the machine for COM ports (call after plugging the radio in).</summary>
    IReadOnlyList<string> RefreshPorts();

    bool Connect(SerialPortOptions options);

    void Disconnect();

    /// <summary>Closes and reopens the link with <paramref name="options"/> (fresh port scan included).</summary>
    bool Restart(SerialPortOptions options);

    /// <summary>Writes a command to the craft. Returns false when not connected.</summary>
    bool Send(string data);
}
