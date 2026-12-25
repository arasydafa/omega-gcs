using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Gcs.Transport.Links;

/// <summary>
/// UDP telemetry link: binds a local port for the downlink (one datagram = one frame)
/// and, when a remote endpoint is configured, sends commands to it. Never throws;
/// failures land in <see cref="LastError"/> and are announced via <see cref="Faulted"/>.
/// </summary>
public sealed class UdpTelemetryLink : ITelemetryLink
{
    private readonly int _listenPort;
    private readonly string? _remoteHost;
    private readonly int _remotePort;
    private readonly string _allowedSender;
    private readonly object _gate = new();

    private UdpClient? _udp;
    private CancellationTokenSource? _receiveCts;

    private volatile LinkHealth _health = LinkHealth.Down;
    private string? _lastError;

    /// <param name="listenPort">Local port to bind; 0 picks an ephemeral port (see <see cref="BoundPort"/>).</param>
    /// <param name="remoteHost">Optional uplink target; without it <see cref="Send"/> refuses.</param>
    /// <param name="remotePort">Uplink target port.</param>
    /// <param name="allowedSender">
    /// When set, only datagrams from this IP address are accepted, whatever their port.
    /// </param>
    public UdpTelemetryLink(
        int listenPort, string? remoteHost = null, int remotePort = 0, string? allowedSender = null)
    {
        _allowedSender = allowedSender?.Trim() ?? string.Empty;
        _listenPort = listenPort;
        _remoteHost = remoteHost;
        _remotePort = remotePort;
    }

    public string Kind => "udp";

    public string Description => _remoteHost is null
        ? $"listen :{_listenPort}"
        : $"listen :{_listenPort} -> {_remoteHost}:{_remotePort}";

    public LinkHealth Health => _health;

    public bool IsConnected => _health == LinkHealth.Up;

    public string? LastError => _lastError;

    /// <summary>Port actually bound after <see cref="Open"/> (resolved when the configured port was 0).</summary>
    public int BoundPort { get; private set; }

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

        // A filter that cannot be read must not silently become "accept everyone".
        IPAddress? allowed = null;
        if (_allowedSender.Length > 0 && !IPAddress.TryParse(_allowedSender, out allowed))
        {
            Fail($"'{_allowedSender}' is not an IP address; fix the allowed UDP sender.");
            return false;
        }

        try
        {
            var udp = new UdpClient(new IPEndPoint(IPAddress.Any, _listenPort));
            var cts = new CancellationTokenSource();

            lock (_gate)
            {
                _udp = udp;
                _receiveCts = cts;
                BoundPort = ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
                _health = LinkHealth.Up;
            }

            _ = Task.Run(() => ReceiveLoopAsync(udp, allowed, cts.Token));
            return true;
        }
        catch (Exception ex)
        {
            Fail($"UDP bind on port {_listenPort} failed: {ex.Message}");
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
        if (_remoteHost is null || _remotePort <= 0)
        {
            _lastError = "udp link has no remote endpoint configured.";
            return false;
        }

        lock (_gate)
        {
            if (_udp is null || _health != LinkHealth.Up)
                return false;

            try
            {
                var datagram = Encoding.ASCII.GetBytes(data);
                _udp.Send(datagram, datagram.Length, _remoteHost, _remotePort);
                return true;
            }
            catch (Exception ex)
            {
                // Monitor is reentrant, so Fail may take the lock again on this thread.
                Fail($"UDP send to {_remoteHost}:{_remotePort} failed: {ex.Message}");
                return false;
            }
        }
    }

    public void Dispose() => Close();

    private async Task ReceiveLoopAsync(UdpClient udp, IPAddress? allowed, CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                UdpReceiveResult frame = await udp.ReceiveAsync(token).ConfigureAwait(false);

                if (allowed is not null && !allowed.Equals(frame.RemoteEndPoint.Address))
                    continue;

                // One datagram = one frame; strip any stray line terminators.
                string line = Encoding.ASCII.GetString(frame.Buffer).TrimEnd('\r', '\n');
                if (line.Length > 0)
                    LineReceived?.Invoke(this, line);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal close.
        }
        catch (Exception ex)
        {
            Fail($"UDP receive on port {BoundPort} failed: {ex.Message}");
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
            _receiveCts?.Cancel();
            _receiveCts?.Dispose();
            _receiveCts = null;

            _udp?.Dispose();
            _udp = null;
        }
    }
}
