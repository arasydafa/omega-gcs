using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Gcs.Transport.Video;

namespace Gcs.Tests;

/// <summary>
/// MJPEG camera transport: the SOI/EOI frame scanner (indifferent to multipart framing)
/// and the client state machine (streaming, refusal, idle-close, disconnect), exercised
/// against a raw loopback TcpListener that speaks just enough HTTP to stream multipart
/// frames like an IP camera or ESP32-CAM would.
/// </summary>
public sealed class MjpegClientTests
{
    // ----- JpegFrameScanner ------------------------------------------------

    [Fact]
    public void Scanner_Extracts_Frames_Even_When_Chunks_Split_Every_Marker()
    {
        var first = Frame(0x01, 0x02, 0x03);
        var second = Frame(0x04, 0x05);
        var stream = Join(Junk(0x11, 0x22, 0xFF, 0x00), first, second);

        var scanner = new JpegFrameScanner();
        var frames = new List<byte[]>();

        // One byte per push: every marker straddles a chunk boundary.
        foreach (byte b in stream)
            frames.AddRange(scanner.Push(new[] { b }));

        Assert.Equal(2, frames.Count);
        Assert.Equal(first, frames[0]);
        Assert.Equal(second, frames[1]);
    }

    [Fact]
    public void Scanner_Keeps_Restart_Stuffed_And_Fill_Bytes_Inside_The_Frame()
    {
        // FF D0 = restart marker, FF 00 = stuffed byte, FF FF = fill: none of them may
        // end the scan; only FF D9 (EOI) does.
        var frame = Frame(0xAA, 0xFF, 0xD0, 0x00, 0xFF, 0x00, 0xFF, 0xFF, 0x11);

        var scanner = new JpegFrameScanner();
        var only = Assert.Single(scanner.Push(frame));

        Assert.Equal(frame, only);
    }

    [Fact]
    public void Scanner_Skips_Junk_Until_The_First_Soi()
    {
        var frame = Frame(0x5A);
        var scanner = new JpegFrameScanner();

        var only = Assert.Single(scanner.Push(Join(Junk(0x00, 0xFF, 0x13, 0xD8, 0x44), frame)));

        Assert.Equal(frame, only);
    }

    [Fact]
    public void Scanner_Returns_Every_Frame_From_One_Chunk_In_Order()
    {
        var expected = Enumerable.Range(0, 5).Select(i => Frame((byte)(0x30 + i))).ToArray();

        var scanner = new JpegFrameScanner();
        var frames = scanner.Push(Join(expected));

        Assert.Equal(expected, frames);
    }

    [Fact]
    public void Scanner_Drops_An_Overlong_Corrupt_Frame_And_Resyncs_On_The_Next()
    {
        // A run that never finds its EOI would buffer forever without the cap; once the
        // cap trips, the scanner must resync on the next real SOI.
        var scanner = new JpegFrameScanner(maxFrameBytes: 16);
        var corrupt = Join(Junk(0xFF, 0xD8), Repeat(0xAA, 64));
        var good = Frame(0x01);

        Assert.Empty(scanner.Push(corrupt));
        var only = Assert.Single(scanner.Push(good));
        Assert.Equal(good, only);
    }

    // ----- MjpegClient -----------------------------------------------------

    [Fact]
    public void Connect_Delivers_The_Burst_Frames_In_Order_While_Streaming()
    {
        var payloads = new[] { Frame(0xA1), Frame(0xB2, 0xB3), Frame(0xC4) };
        using var server = new LoopbackMjpegServer(payloads);
        using var client = new MjpegClient();
        var received = new ConcurrentQueue<byte[]>();
        client.FrameReceived += (_, e) => received.Enqueue(e.Jpeg);

        Assert.True(client.Connect($"http://127.0.0.1:{server.Port}/stream"));
        Assert.True(WaitUntil(() => received.Count >= payloads.Length), "no frames arrived in time");

        Assert.Equal(MjpegState.Streaming, client.State);
        Assert.Equal(payloads, received.ToArray());
        Assert.Equal(payloads.Length, client.FrameCount);
        Assert.Null(client.LastError);
    }

    [Fact]
    public void Connect_Rejects_Addresses_That_Arent_Http_With_The_Reason()
    {
        using var client = new MjpegClient();

        Assert.False(client.Connect("not-a-url"));
        Assert.Contains("http", client.LastError, StringComparison.OrdinalIgnoreCase);

        Assert.False(client.Connect("ftp://192.168.1.5/stream"));
        Assert.Contains("http", client.LastError, StringComparison.OrdinalIgnoreCase);

        // Nothing was dialled, so the state never left idle.
        Assert.Equal(MjpegState.Disconnected, client.State);
    }

    [Fact]
    public void Connect_To_A_Refused_Port_Faults_With_A_Reason()
    {
        using var client = new MjpegClient();

        // Port 1 on loopback: nothing listens there, so the refusal is immediate.
        Assert.True(client.Connect("http://127.0.0.1:1/stream"));

        Assert.True(WaitUntil(() => client.State == MjpegState.Faulted, 10000), "did not fault in time");
        Assert.False(string.IsNullOrWhiteSpace(client.LastError));
    }

    [Fact]
    public void Disconnect_Stops_Delivery_And_Stays_Disconnected()
    {
        var payloads = Enumerable.Range(0, 3).Select(i => Frame((byte)(0x10 + i))).ToArray();
        using var server = new LoopbackMjpegServer(payloads, LoopbackMjpegServer.Behavior.Repeat);
        using var client = new MjpegClient();
        var received = new ConcurrentQueue<byte[]>();
        client.FrameReceived += (_, e) => received.Enqueue(e.Jpeg);

        Assert.True(client.Connect($"http://127.0.0.1:{server.Port}/stream"));
        Assert.True(WaitUntil(() => received.Count >= 2, 10000), "no frames arrived in time");

        client.Disconnect();
        Assert.Equal(MjpegState.Disconnected, client.State);

        // Let in-flight work drain, then prove the stale run cannot keep publishing:
        // the server is still writing, yet delivery and counters must freeze.
        Thread.Sleep(150);
        var settledFrames = received.Count;
        var settledCount = client.FrameCount;
        Thread.Sleep(300);

        Assert.Equal(MjpegState.Disconnected, client.State);
        Assert.Equal(settledFrames, received.Count);
        Assert.Equal(settledCount, client.FrameCount);
    }

    [Fact]
    public void Server_Closing_The_Stream_Faults_With_The_Reason()
    {
        var payloads = new[] { Frame(0x77) };
        using var server = new LoopbackMjpegServer(payloads, LoopbackMjpegServer.Behavior.Close);
        using var client = new MjpegClient();
        var received = new ConcurrentQueue<byte[]>();
        client.FrameReceived += (_, e) => received.Enqueue(e.Jpeg);

        Assert.True(client.Connect($"http://127.0.0.1:{server.Port}/stream"));

        Assert.True(WaitUntil(() => client.State == MjpegState.Faulted), "did not fault in time");
        Assert.Contains("closed", client.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(payloads, received.ToArray()); // the frames before the EOF all landed
    }

    // ----- helpers ---------------------------------------------------------

    /// <summary>A minimal JPEG-shaped payload: SOI, body, EOI.</summary>
    private static byte[] Frame(params byte[] body)
    {
        var bytes = new byte[body.Length + 4];
        bytes[0] = 0xFF;
        bytes[1] = 0xD8;
        body.CopyTo(bytes, 2);
        bytes[^2] = 0xFF;
        bytes[^1] = 0xD9;
        return bytes;
    }

    /// <summary>Exact junk bytes that must never be mistaken for a frame.</summary>
    private static byte[] Junk(params byte[] bytes) => bytes;

    /// <summary>A run of one byte, for the overlong-frame guard.</summary>
    private static byte[] Repeat(byte value, int count)
    {
        var bytes = new byte[count];
        Array.Fill(bytes, value);
        return bytes;
    }

    private static byte[] Join(params byte[][] parts)
    {
        using var stream = new MemoryStream();
        foreach (var part in parts)
            stream.Write(part);
        return stream.ToArray();
    }

    private static bool WaitUntil(Func<bool> condition, int timeoutMilliseconds = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMilliseconds;
        while (Environment.TickCount64 < deadline)
        {
            if (condition())
                return true;
            Thread.Sleep(20);
        }

        return condition();
    }

    /// <summary>
    /// Loopback MJPEG server on a raw TcpListener: reads one GET, writes a multipart
    /// burst, then either holds the socket open (default), keeps cycling frames
    /// (disconnect proofs) or closes right after the burst (EOF proofs).
    /// </summary>
    private sealed class LoopbackMjpegServer : IDisposable
    {
        public enum Behavior
        {
            Hold,
            Repeat,
            Close,
        }

        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();
        private readonly byte[][] _frames;
        private readonly byte[] _burst;
        private readonly Behavior _behavior;
        private int _next;

        public LoopbackMjpegServer(byte[][] frames, Behavior behavior = Behavior.Hold)
        {
            _frames = frames;
            _behavior = behavior;
            _burst = BuildBurst(frames);

            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _ = Task.Run(AcceptLoopAsync);
        }

        public int Port { get; }

        public void Dispose()
        {
            _cts.Cancel();
            _listener.Stop();
            _cts.Dispose();
        }

        private static byte[] BuildBurst(byte[][] frames)
        {
            using var stream = new MemoryStream();
            var head = Encoding.ASCII.GetBytes(
                "HTTP/1.1 200 OK\r\n" +
                "Content-Type: multipart/x-mixed-replace; boundary=frame\r\n" +
                "Cache-Control: no-cache\r\nConnection: close\r\n\r\n");
            stream.Write(head);

            foreach (var jpeg in frames)
            {
                stream.Write(Encoding.ASCII.GetBytes(
                    "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: " +
                    jpeg.Length +
                    "\r\n\r\n"));
                stream.Write(jpeg);
                stream.Write("\r\n"u8);
            }

            return stream.ToArray();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = await _listener.AcceptTcpClientAsync(_cts.Token);
                }
                catch
                {
                    return; // Listener stopped (dispose).
                }

                _ = Task.Run(() => ServeAsync(client));
            }
        }

        private async Task ServeAsync(TcpClient client)
        {
            using (client)
            {
                try
                {
                    var stream = client.GetStream();

                    // Swallow the request headers before answering.
                    var pending = new List<byte>(256);
                    var chunk = new byte[1024];
                    while (!HasHeaderEnd(pending))
                    {
                        var read = await stream.ReadAsync(chunk, _cts.Token);
                        if (read == 0)
                            return;
                        for (var i = 0; i < read; i++)
                            pending.Add(chunk[i]);
                    }

                    await stream.WriteAsync(_burst, _cts.Token);

                    switch (_behavior)
                    {
                        case Behavior.Close:
                            return;

                        case Behavior.Repeat:
                            while (!_cts.IsCancellationRequested)
                            {
                                await Task.Delay(25, _cts.Token);
                                var jpeg = _frames[_next++ % _frames.Length];
                                await stream.WriteAsync(FramePart(jpeg), _cts.Token);
                                await stream.WriteAsync(jpeg, _cts.Token);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes("\r\n"), _cts.Token);
                            }

                            break;

                        default:
                            await Task.Delay(Timeout.Infinite, _cts.Token);
                            break;
                    }
                }
                catch
                {
                    // Client gone or shutting down.
                }
            }
        }

        private static byte[] FramePart(byte[] jpeg) => Encoding.ASCII.GetBytes(
            "--frame\r\nContent-Type: image/jpeg\r\nContent-Length: " +
            jpeg.Length +
            "\r\n\r\n");

        private static bool HasHeaderEnd(List<byte> pending)
        {
            if (pending.Count < 4)
                return false;

            var n = pending.Count;
            return pending[n - 4] == '\r' && pending[n - 3] == '\n'
                && pending[n - 2] == '\r' && pending[n - 1] == '\n';
        }
    }
}
