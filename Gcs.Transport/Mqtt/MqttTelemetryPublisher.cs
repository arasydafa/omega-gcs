using System.Threading.Channels;

namespace Gcs.Transport.Mqtt;

/// <summary>
/// Queues telemetry frames and publishes them on a dedicated background worker.
///
/// Parity with the base GUI's "MQTT thread": publishing never happens on the serial
/// callback (or the UI thread) — frames are enqueued and drained by a single background
/// task that owns all broker I/O. If the broker is unreachable the failure is reported
/// through <see cref="Faulted"/> once, and the worker keeps retrying with a growing
/// delay; frames wait in a bounded queue that drops the oldest when it is full.
/// </summary>
public sealed class MqttTelemetryPublisher : IAsyncDisposable
{
    /// <summary>Frames kept while the broker is away, about 40 minutes at 4 Hz.</summary>
    private const int QueueCapacity = 10_000;

    private readonly Func<int, TimeSpan> _retryDelay;
    private readonly MqttOptions _options;
    private readonly IMqttTransport _transport;
    private readonly object _gate = new();

    private Channel<string>? _channel;
    private Task? _worker;
    private CancellationTokenSource? _stopping;
    private bool _disposed;
    private long _published;
    private long _dropped;

    public MqttTelemetryPublisher(
        MqttOptions options,
        IMqttTransport? transport = null,
        Func<int, TimeSpan>? retryDelay = null)
    {
        _options = options ?? new MqttOptions();
        _transport = transport ?? new MqttnetTransport();
        _retryDelay = retryDelay ?? DefaultRetryDelay;
    }

    private static TimeSpan DefaultRetryDelay(int failures)
        => TimeSpan.FromSeconds(failures switch { 1 => 1, 2 => 2, 3 => 5, 4 => 10, _ => 30 });

    /// <summary>Raised on the worker thread when the broker is first lost.</summary>
    public event EventHandler<string>? Faulted;

    /// <summary>Raised on the worker thread when the broker is reached again after a loss.</summary>
    public event EventHandler? Recovered;

    public bool IsRunning { get; private set; }

    /// <summary>True while the broker connection is up.</summary>
    public bool IsConnected { get; private set; }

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

            _stopping = new CancellationTokenSource();
            var channel = Channel.CreateBounded<string>(
                new BoundedChannelOptions(QueueCapacity)
                {
                    FullMode = BoundedChannelFullMode.DropOldest,
                    SingleReader = true,
                },
                _ => Interlocked.Increment(ref _dropped));
            _channel = channel;
            CancellationToken stopping = _stopping.Token;

            IsRunning = true;

            // Capture the channel/token in locals. StopAsync clears the fields as part of
            // its handshake; the worker must not read them again after the task starts.
            _worker = Task.Run(() => RunAsync(channel.Reader, stopping));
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
        CancellationTokenSource? stopping;

        lock (_gate)
        {
            if (_worker is null)
                return;

            worker = _worker;
            stopping = _stopping;
            _channel?.Writer.TryComplete();
            _worker = null;
            _stopping = null;
            _channel = null;
        }

        // Ends a retry wait at once; a healthy connection still drains its queue.
        stopping?.Cancel();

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
            stopping?.Dispose();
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

    private async Task RunAsync(ChannelReader<string> reader, CancellationToken stopping)
    {
        string? pending = null;
        int failures = 0;
        bool lost = false;

        while (true)
        {
            try
            {
                await _transport.ConnectAsync(_options, CancellationToken.None).ConfigureAwait(false);
                IsConnected = true;
                if (lost)
                {
                    lost = false;
                    Recovered?.Invoke(this, EventArgs.Empty);
                }

                while (true)
                {
                    if (pending is null)
                    {
                        if (!await reader.WaitToReadAsync(CancellationToken.None).ConfigureAwait(false))
                        {
                            await DisconnectQuietlyAsync().ConfigureAwait(false);
                            return;
                        }

                        if (!reader.TryRead(out pending))
                            continue;
                    }

                    await _transport.PublishAsync(_options.Topic, pending, CancellationToken.None)
                        .ConfigureAwait(false);
                    pending = null;
                    failures = 0;
                    Interlocked.Increment(ref _published);
                }
            }
            catch (Exception ex)
            {
                failures++;
                if (!lost)
                {
                    lost = true;
                    IsConnected = false;
                    Faulted?.Invoke(this, ex.Message);
                }

                await DisconnectQuietlyAsync().ConfigureAwait(false);

                try
                {
                    await Task.Delay(_retryDelay(failures), stopping).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        // Stopped while the broker was away: what is still queued will never be sent.
        if (pending is not null)
            Interlocked.Increment(ref _dropped);
        while (reader.TryRead(out _))
            Interlocked.Increment(ref _dropped);
    }

    private async Task DisconnectQuietlyAsync()
    {
        IsConnected = false;
        try
        {
            await _transport.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Already gone.
        }
    }
}
