using System.Net.Http;

namespace Gcs.Transport.Video;

/// <summary>Connection state of an MJPEG stream.</summary>
public enum MjpegState
{
    Disconnected,
    Connecting,
    Streaming,
    Faulted,
}

/// <summary>One complete JPEG frame read from the stream. Raised on a background thread.</summary>
public sealed class MjpegFrameEventArgs : EventArgs
{
    public MjpegFrameEventArgs(byte[] jpeg)
    {
        Jpeg = jpeg;
    }

    /// <summary>The frame payload exactly as it came off the wire (SOI..EOI).</summary>
    public byte[] Jpeg { get; }
}

/// <summary>
/// Reads an MJPEG (multipart/x-mixed-replace) HTTP stream and raises one event per JPEG
/// frame. Transport-level only: it hands out bytes and a state, it never decodes an
/// image, so it stays free of any UI dependency and works against any MJPEG source -
/// an ESP32-CAM access point, an IP camera, a companion computer or a local test server.
///
/// The read loop runs on a background task; <see cref="StateChanged"/> and
/// <see cref="FrameReceived"/> fire there, so subscribers marshal to their own thread.
/// </summary>
public sealed class MjpegClient : IDisposable
{
    /// <summary>Time allowed for the server to answer the request at all.</summary>
    public const int ConnectTimeoutMilliseconds = 8000;

    /// <summary>Silence allowed once streaming: a camera that sends nothing for this long is treated as dead.</summary>
    public const int IdleTimeoutMilliseconds = 20000;

    private readonly object _gate = new();
    private readonly HttpClient _http;

    /// <summary>Cancellation for the current run; identity doubles as the "is this run still current" check.</summary>
    private CancellationTokenSource? _run;

    private Task? _loop;
    private bool _disposed;

    public MjpegClient()
    {
        // Camera streams live on the LAN; a system proxy would only get in the way, and
        // there is no default timeout so a live stream can run for the whole session.
        _http = new HttpClient(new SocketsHttpHandler { UseProxy = false })
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    /// <summary>Current connection state.</summary>
    public MjpegState State { get; private set; } = MjpegState.Disconnected;

    /// <summary>Why the stream faulted (or why a connect was refused); null otherwise.</summary>
    public string? LastError { get; private set; }

    /// <summary>The URL the client is (or was last) reading.</summary>
    public string? Url { get; private set; }

    /// <summary>Frames delivered since the last <see cref="Connect"/>.</summary>
    public long FrameCount { get; private set; }

    /// <summary>State or error changed. Raised on a background thread.</summary>
    public event EventHandler? StateChanged;

    /// <summary>One complete JPEG frame arrived. Raised on a background thread.</summary>
    public event EventHandler<MjpegFrameEventArgs>? FrameReceived;

    /// <summary>
    /// Starts reading <paramref name="url"/> in the background. Returns false with
    /// <see cref="LastError"/> set when the URL is not an absolute http(s) address; every
    /// other outcome (server down, refused, bad status, idle) surfaces through
    /// <see cref="StateChanged"/> as <see cref="MjpegState.Faulted"/>.
    /// </summary>
    public bool Connect(string? url)
    {
        if (_disposed)
        {
            LastError = "camera client disposed";
            return false;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            LastError = $"Not an http stream URL: '{url}'";
            StateChanged?.Invoke(this, EventArgs.Empty);
            return false;
        }

        CancellationToken token;
        lock (_gate)
        {
            _run?.Cancel();
            _run = new CancellationTokenSource();
            token = _run.Token;
            Url = uri.ToString();
            FrameCount = 0;
        }

        // Connecting first, then spawn: the loop can only publish Streaming after this,
        // and any previous run is already stale (its token no longer matches), so it can
        // no longer overwrite the state we are about to show.
        SetState(MjpegState.Connecting, null);

        lock (_gate)
        {
            if (_disposed)
                return false;
            _loop = Task.Run(() => RunAsync(uri, token), CancellationToken.None);
        }

        return true;
    }

    /// <summary>Cancels the current run and returns to <see cref="MjpegState.Disconnected"/>. Safe to call when already idle.</summary>
    public void Disconnect()
    {
        lock (_gate)
        {
            _run?.Cancel();
            _run = null;
        }

        SetState(MjpegState.Disconnected, null);
    }

    public void Dispose()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _run?.Cancel();
            _run = null;
            loop = _loop;
        }

        try
        {
            loop?.Wait(1000);
        }
        catch
        {
            // Best effort on shutdown.
        }

        SetState(MjpegState.Disconnected, null);
        _http.Dispose();
    }

    // ----- read loop ------------------------------------------------------

    private async Task RunAsync(Uri uri, CancellationToken token)
    {
        var established = false;

        try
        {
            using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            connectCts.CancelAfter(ConnectTimeoutMilliseconds);

            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, connectCts.Token)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                Fault(token, $"stream answered {(int)response.StatusCode} {response.ReasonPhrase}");
                return;
            }

            established = true;
            SetStateIfCurrent(token, MjpegState.Streaming, null);

            using var body = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            var scanner = new JpegFrameScanner();
            var buffer = new byte[16 * 1024];

            while (!token.IsCancellationRequested)
            {
                using var readCts = CancellationTokenSource.CreateLinkedTokenSource(token);
                readCts.CancelAfter(IdleTimeoutMilliseconds);

                int read = await body.ReadAsync(buffer, readCts.Token).ConfigureAwait(false);
                if (read == 0)
                {
                    // Server closed the socket: a finished stream, not a finished flight.
                    Fault(token, "stream closed by the server");
                    return;
                }

                foreach (byte[] frame in scanner.Push(buffer.AsSpan(0, read)))
                    RaiseFrame(token, frame);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            SetStateIfCurrent(token, MjpegState.Disconnected, null);
        }
        catch (OperationCanceledException)
        {
            Fault(token, established
                ? $"stream went silent (no data for {IdleTimeoutMilliseconds / 1000}s)"
                : $"no stream within {ConnectTimeoutMilliseconds / 1000}s");
        }
        catch (Exception ex)
        {
            Fault(token, ex.Message);
        }
    }

    // ----- state plumbing -------------------------------------------------

    /// <summary>True while <paramref name="token"/> belongs to the active run (stale runs must publish nothing).</summary>
    private bool IsCurrent(CancellationToken token)
    {
        lock (_gate)
            return !_disposed && _run is { } run && run.Token == token;
    }

    private void Fault(CancellationToken token, string reason)
        => SetStateIfCurrent(token, MjpegState.Faulted, reason);

    private void SetStateIfCurrent(CancellationToken token, MjpegState state, string? error)
    {
        if (IsCurrent(token))
            SetState(state, error);
    }

    private void SetState(MjpegState state, string? error)
    {
        bool changed;
        lock (_gate)
        {
            changed = State != state || !string.Equals(LastError, error, StringComparison.Ordinal);
            State = state;
            LastError = error;
        }

        if (changed)
            StateChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RaiseFrame(CancellationToken token, byte[] jpeg)
    {
        if (!IsCurrent(token))
            return;

        lock (_gate)
        {
            if (!_disposed && _run is { } run && run.Token == token)
                FrameCount++;
            else
                return;
        }

        FrameReceived?.Invoke(this, new MjpegFrameEventArgs(jpeg));
    }
}
