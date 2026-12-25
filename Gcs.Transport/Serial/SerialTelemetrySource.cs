using System.IO.Ports;

namespace Gcs.Transport.Serial;

/// <summary>
/// <see cref="ISerialTelemetrySource"/> backed by <see cref="SerialPort"/>.
///
/// All failures are reported through <see cref="LastError"/> / <see cref="Faulted"/> rather
/// than thrown, so the UI can show "Can't Connect To Serial Port" exactly like the base GUI.
/// </summary>
public sealed class SerialTelemetrySource : ISerialTelemetrySource
{
    private readonly object _gate = new();
    private SerialPort? _port;
    private string? _activePortName;
    private SerialLineFramer? _framer;
    private string _commandTerminator = string.Empty;

    public event EventHandler<string>? LineReceived;

    public event EventHandler<string>? Faulted;

    /// <summary>Partial frames discarded because they went stale or exceeded the buffer cap.</summary>
    public long PartialFrameDrops
    {
        get
        {
            lock (_gate)
            {
                return _framer?.PartialDrops ?? 0;
            }
        }
    }

    public bool IsConnected
    {
        get
        {
            lock (_gate)
            {
                return _port?.IsOpen == true;
            }
        }
    }

    public string? ActivePortName
    {
        get
        {
            lock (_gate)
            {
                return _activePortName;
            }
        }
    }

    public string? LastError { get; private set; }

    public IReadOnlyList<string> RefreshPorts()
    {
        try
        {
            return SerialPort.GetPortNames();
        }
        catch (Exception ex)
        {
            LastError = $"Cannot list serial ports: {ex.Message}";
            return Array.Empty<string>();
        }
    }

    public bool Connect(SerialPortOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.PortName))
            return Fail("No serial port selected.");

        lock (_gate)
        {
            try
            {
                CloseLocked();

                var port = new SerialPort(options.PortName, options.BaudRate)
                {
                    ReadBufferSize = 4096,
                    WriteBufferSize = 4096,
                    // Commands are written from the UI thread; a stalled adapter must
                    // fail the write instead of freezing the station.
                    WriteTimeout = 1000,
                };
                port.DataReceived += OnDataReceived;
                port.Open();

                _port = port;
                _activePortName = options.PortName;
                _framer = new SerialLineFramer(options.EffectiveFrameTerminator);
                _commandTerminator = options.CommandTerminator ?? string.Empty;
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                CloseLocked();
                return Fail(ex.Message);
            }
        }
    }

    public void Disconnect()
    {
        lock (_gate)
        {
            CloseLocked();
        }
    }

    public bool Restart(SerialPortOptions options)
    {
        Disconnect();
        return Connect(options);
    }

    public bool Send(string data)
    {
        lock (_gate)
        {
            if (_port is not { IsOpen: true })
                return Fail("Serial port is not connected.");

            try
            {
                _port.Write(AppendCommandTerminator(data, _commandTerminator));
                LastError = null;
                return true;
            }
            catch (Exception ex)
            {
                return Fail(ex.Message);
            }
        }
    }

    public void Dispose()
    {
        Disconnect();
        GC.SuppressFinalize(this);
    }

    private void OnDataReceived(object? sender, SerialDataReceivedEventArgs e)
    {
        List<string>? lines = null;
        string? error = null;

        lock (_gate)
        {
            if (_port is null || _framer is null)
                return;

            try
            {
                // ReadExisting returns what is already buffered and never blocks waiting
                // for a terminator; the framer owns partial-frame state across events.
                string chunk = _port.ReadExisting();
                if (chunk.Length > 0)
                    lines = _framer.Feed(chunk).ToList();
            }
            catch (Exception ex)
            {
                // Port yanked mid-read, buffer overflow, etc. Never kill the reader thread.
                error = ex.Message;
            }
        }

        // Raised outside the lock: subscribers may be slow, or call back into the transport.
        if (error is not null)
        {
            Faulted?.Invoke(this, error);
            return;
        }

        if (lines is null)
            return;

        foreach (string line in lines)
            LineReceived?.Invoke(this, line);
    }

    /// <summary>
    /// Appends the configured command terminator exactly once. Public so the framing
    /// contract can be tested without a real COM port.
    /// </summary>
    public static string AppendCommandTerminator(string data, string? terminator)
    {
        if (string.IsNullOrEmpty(data) || string.IsNullOrEmpty(terminator))
            return data ?? string.Empty;

        return data.EndsWith(terminator, StringComparison.Ordinal)
            ? data
            : data + terminator;
    }

    private void CloseLocked()
    {
        if (_port is null)
            return;

        try
        {
            _port.DataReceived -= OnDataReceived;
            if (_port.IsOpen)
                _port.Close();
        }
        catch
        {
            // Closing is best-effort.
        }
        finally
        {
            _port.Dispose();
            _port = null;
            _activePortName = null;
            _framer = null;
            _commandTerminator = string.Empty;
        }
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
