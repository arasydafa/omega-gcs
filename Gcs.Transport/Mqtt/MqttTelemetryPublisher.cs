using System.Threading.Channels;

namespace Gcs.Transport.Mqtt;

/// <summary>
/// Queues telemetry frames and publishes them on a dedicated background worker.
///
/// Parity with the base GUI's "MQTT thread": publishing never happens on the serial
/// callback (or the UI thread) — frames are enqueued and drained by a single background
/// task that owns all broker I/O. If the broker is unreachable the failure is reported
/// through <see cref="Faulted"/> instead of taking anything down.
/// </summary>
public sealed class MqttTelemetryPublisher : IAsyncDisposable
{
    private readonly MqttOptions _options;
    private readonly IMqttTransport _transport;
    private readonly object _gate = new();

    private Channel<string>? _channel;
    private Task? _worker;
    private CancellationTokenSource? _cts;
    private bool _disposed;
    private long _published;
    private long _dropped;

    public MqttTelemetryPublisher(MqttOptions options, IMqttTransport? transport = null)
        => (_options, _transport) = (options ?? new MqttOptions(), transport ?? new MqttnetTransport());

    /// <summary>Raised on the worker thread when connecting or publishing fails.</summary>
    public event EventHandler<string>? Faulted;

    public bool IsRunning { get; private set; }

    public long PublishedCount => Interlocked.Read(ref _published);

    /// <summary>Frames that were not accepted for delivery (disabled, stopped or full queue).</summary>
    public long DroppedCount => Interlocked.Read(ref _dropped);

    public bool Enabled => _options.Enabled;

    /// <summary>Starts the background worker. Returns false when MQTT is disabled in settings.</summary>
    public bool Start()
    {
        lock (_gate)
        {
            if (_disposed || !_options.Enabled || IsRunning)
                return _options.Enabled && IsRunning;

            _cts = new CancellationTokenSource();
            var channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
            });
            _channel = channel;
            CancellationToken token = _cts.Token;

            IsRunning = true;

            // Capture the channel/token in locals. StopAsync clears the fields as part of
            // its handshake; the worker must not read them again after the task starts.
            _worker = Task.Run(() => RunAsync(channel, token));
            return true;
        }
    }

    /// <summary>Enqueues one frame. Returns false (and counts a drop) when nothing will send it.</summary>
    public bool Publish(string payload)
    {
        lock (_gate)
        {
            if (_disposed || !IsRunning || _channel is null || !_channel.Writer.TryWrite(payload))
            {
                Interlocked.Increment(ref _dropped);
                return false;
            }

            return true;
        }
    }

    /// <summary>Drains what is already queued, disconnects and stops the worker.</summary>
    public async Task StopAsync()
    {
        Task? worker;
        CancellationTokenSource? cts;

        lock (_gate)
        {
            if (_worker is null)
                return;

            worker = _worker;
            cts = _cts;
            _channel?.Writer.TryComplete();
            _worker = null;
            _cts = null;
            _channel = null;
        }

        try
        {
            await worker.ConfigureAwait(false);
        }
        catch
        {
            // Failures are reported through Faulted; stopping is best-effort.
        }
        finally
        {
            cts?.Cancel();
            cts?.Dispose();
            IsRunning = false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        await StopAsync().ConfigureAwait(false);
        await _transport.DisposeAsync().ConfigureAwait(false);
    }

    private async Task RunAsync(Channel<string> channel, CancellationToken cancellationToken)
    {
        try
        {
            await _transport.ConnectAsync(_options, cancellationToken).ConfigureAwait(false);

            await foreach (string payload in channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                await _transport.PublishAsync(_options.Topic, payload, cancellationToken).ConfigureAwait(false);
                Interlocked.Increment(ref _published);
            }

            await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stop requested: drain was cancelled, tear the link down quietly.
            try
            {
                await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Already gone.
            }
        }
        catch (Exception ex)
        {
            lock (_gate)
            {
                IsRunning = false;
            }

            Faulted?.Invoke(this, ex.Message);

            try
            {
                await _transport.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
                // Nothing further we can do.
            }
        }
    }
}
