using System.Net.Sockets;
using System.Text;

namespace Gcs.Transport.Links;

/// <summary>
/// TCP telemetry link: connects to a host:port that speaks newline-delimited frames
/// (telemetry downlink, command uplink). Never throws; failures land in
/// <see cref="LastError"/> and are announced via <see cref="Faulted"/>.
/// </summary>
public sealed class TcpTelemetryLink : ITelemetryLink
{
    private static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromSeconds(5);

    private readonly string _host;
    private readonly int _port;
    private readonly TimeSpan _connectTimeout;
    private readonly object _gate = new();

    private TcpClient? _client;
    private StreamReader? _reader;
    private StreamWriter? _writer;
    private CancellationTokenSource? _readCts;

    private volatile LinkHealth _health = LinkHealth.Down;
    private string? _lastError;

    public TcpTelemetryLink(string host, int port, TimeSpan? connectTimeout = null)
    {
        _host = host;
        _port = port;
        _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
    }

    public string Kind => "tcp";

    public string Description => $"{_host}:{_port}";

    public LinkHealth Health => _health;

    public bool IsConnected => _health == LinkHealth.Up;

    public string? LastError => _lastError;

    public event EventHandler<string>? LineReceived;

    public event EventHandler<string>? Faulted;

    public bool Open()
    {
        lock (_gate)
        {
            if (_health == LinkHealth.Up)
                return true;

            _health = LinkHealth.Connecting;
            _lastError = null;
        }

        try
        {
            var client = new TcpClient();
            client.ConnectAsync(_host, _port).WaitAsync(_connectTimeout).GetAwaiter().GetResult();
            client.NoDelay = true;

            var stream = client.GetStream();
            var reader = new StreamReader(
                stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false,
                bufferSize: 1024, leaveOpen: true);
            var writer = new StreamWriter(
                stream, Encoding.ASCII,
                bufferSize: 1024, leaveOpen: true)
            {
                AutoFlush = true,
                NewLine = "\n",
            };
            var cts = new CancellationTokenSource();

            lock (_gate)
            {
                _client = client;
                _reader = reader;
                _writer = writer;
                _readCts = cts;
                _health = LinkHealth.Up;
            }

            _ = Task.Run(() => ReadLoopAsync(reader, cts.Token));
            return true;
        }
        catch (Exception ex)
        {
            Fail($"TCP connect to {Description} failed: {Root(ex).Message}");
            return false;
        }
    }

    public bool Close()
    {
        CloseCore();
        _health = LinkHealth.Down;
        return true;
    }

    public bool Send(string data)
    {
        lock (_gate)
        {
            if (_writer is null || _health != LinkHealth.Up)
                return false;

            try
            {
                _writer.Write(data);
                if (!data.EndsWith('\n'))
                    _writer.Write('\n');
                return true;
            }
            catch (Exception ex)
            {
                // Monitor is reentrant, so Fail may take the lock again on this thread.
                Fail($"TCP write to {Description} failed: {ex.Message}");
                return false;
            }
        }
    }

    public void Dispose() => Close();

    private async Task ReadLoopAsync(StreamReader reader, CancellationToken token)
    {
        try
        {
            var lines = new BoundedLineReader(reader);
            while (!token.IsCancellationRequested)
            {
                string? line = await lines.ReadLineAsync(token).ConfigureAwait(false);

                if (line is null)
                {
                    Fail("TCP connection closed by the remote host.");
                    return;
                }

                LineReceived?.Invoke(this, line);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal close.
        }
        catch (Exception ex)
        {
            Fail($"TCP read from {Description} failed: {ex.Message}");
        }
    }

    private void Fail(string message)
    {
        CloseCore();
        _health = LinkHealth.Down;
        _lastError = message;
        Faulted?.Invoke(this, message);
    }

    private void CloseCore()
    {
        lock (_gate)
        {
            _readCts?.Cancel();
            _readCts?.Dispose();
            _readCts = null;

            _writer?.Dispose();
            _writer = null;
            _reader?.Dispose();
            _reader = null;
            _client?.Dispose();
            _client = null;
        }
    }

    private static Exception Root(Exception ex)
        => ex is AggregateException { InnerExceptions.Count: 1 } agg ? agg.InnerExceptions[0] : ex;
}
