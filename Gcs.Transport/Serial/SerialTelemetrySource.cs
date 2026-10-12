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

    public event EventHandler<string>? LineReceived;

    public event EventHandler<string>? Faulted;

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
                    NewLine = options.NewLine,
                    ReadBufferSize = 4096,
                    WriteBufferSize = 4096,
                };
                port.DataReceived += OnDataReceived;
                port.Open();

                _port = port;
                _activePortName = options.PortName;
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
                _port.Write(data);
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
        string? line = null;
        string? error = null;

        lock (_gate)
        {
            if (_port is null)
                return;

            try
            {
                // ReadLine strips the configured NewLine ("\n\r") for us.
                line = _port.ReadLine();
            }
            catch (Exception ex)
            {
                // Port yanked mid-read, buffer overflow, etc. Never kill the reader thread.
                error = ex.Message;
            }
        }

        // Raised outside the lock: subscribers may be slow, or call back into the transport.
        if (error is not null)
            Faulted?.Invoke(this, error);
        else if (line is not null)
            LineReceived?.Invoke(this, line);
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
        }
    }

    private bool Fail(string message)
    {
        LastError = message;
        return false;
    }
}
