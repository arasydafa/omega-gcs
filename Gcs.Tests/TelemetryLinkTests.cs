using System.Net;
using System.Net.Sockets;
using System.Text;
using Gcs.Transport.Links;
using Gcs.Transport.Serial;

namespace Gcs.Tests;

/// <summary>
/// Link contract coverage: TCP and UDP over real loopback sockets, the serial adapter
/// over a fake source, and the link manager's open ordering / failover / relay logic.
/// </summary>
public class TelemetryLinkTests
{
    // ----- TCP ---------------------------------------------------------------

    [Fact]
    public async Task Tcp_Link_Raises_Lines_And_Sends_Back()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var link = new TcpTelemetryLink("127.0.0.1", port, TimeSpan.FromSeconds(5));
        var lines = new List<string>();
        link.LineReceived += (_, line) =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        };

        Assert.True(link.Open(), link.LastError);
        Assert.Equal(LinkHealth.Up, link.Health);
        Assert.True(link.IsConnected);

        using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        var serverStream = server.GetStream();
        await using var serverWriter = new StreamWriter(
            serverStream, Encoding.ASCII,
            bufferSize: 1024, leaveOpen: true)
        {
            AutoFlush = true,
            NewLine = "\n",
        };

        await serverWriter.WriteLineAsync("#CMD,2722,SIMP,C~");

        await WaitUntilAsync(() =>
        {
            lock (lines)
            {
                return lines.Count >= 1;
            }
        });
        lock (lines)
        {
            Assert.Equal("#CMD,2722,SIMP,C~", lines[0]);
        }

        Assert.True(link.Send("#CMD,2722,CX,ON~"));
        var serverReader = new StreamReader(
            serverStream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false,
            bufferSize: 1024, leaveOpen: true);
        var received = await serverReader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("#CMD,2722,CX,ON~", received);

        Assert.True(link.Close());
        Assert.Equal(LinkHealth.Down, link.Health);
        Assert.False(link.Send("after-close"));

        listener.Stop();
    }

    [Fact]
    public async Task Tcp_Link_Drops_An_Oversized_Line_And_Stays_Up()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        using var link = new TcpTelemetryLink("127.0.0.1", port, TimeSpan.FromSeconds(5));
        var lines = new List<string>();
        link.LineReceived += (_, line) =>
        {
            lock (lines)
                lines.Add(line);
        };
        Assert.True(link.Open(), link.LastError);

        using var server = await listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(5));
        byte[] sent = Encoding.ASCII.GetBytes("A\r\nB\rC\n" + new string('x', 40_000) + "\nGOOD\n");
        await server.GetStream().WriteAsync(sent);

        await WaitUntilAsync(() =>
        {
            lock (lines)
                return lines.Count >= 5;
        });
        lock (lines)
        {
            Assert.Equal(new[] { "A", "B", "C", "<oversized line dropped>", "GOOD" }, lines);
        }

        Assert.True(link.IsConnected);
        listener.Stop();
    }

    [Fact]
    public async Task Udp_Link_Ignores_Senders_Outside_The_Allowed_Address()
    {
        using var strict = new UdpTelemetryLink(0, allowedSender: "10.255.255.1");
        using var local = new UdpTelemetryLink(0, allowedSender: "127.0.0.1");
        var fromStrict = new List<string>();
        var fromLocal = new List<string>();
        strict.LineReceived += (_, line) => { lock (fromStrict) fromStrict.Add(line); };
        local.LineReceived += (_, line) => { lock (fromLocal) fromLocal.Add(line); };
        Assert.True(strict.Open(), strict.LastError);
        Assert.True(local.Open(), local.LastError);

        using var sender = new UdpClient();
        byte[] frame = Encoding.ASCII.GetBytes("FRAME");
        await sender.SendAsync(frame, frame.Length, "127.0.0.1", strict.BoundPort);
        await sender.SendAsync(frame, frame.Length, "127.0.0.1", local.BoundPort);

        await WaitUntilAsync(() => { lock (fromLocal) return fromLocal.Count == 1; });
        await Task.Delay(200);
        lock (fromStrict)
            Assert.Empty(fromStrict);
    }

    [Fact]
    public void Udp_Link_Refuses_An_Unreadable_Sender_Filter()
    {
        using var link = new UdpTelemetryLink(0, allowedSender: "the radio");

        Assert.False(link.Open());
        Assert.Contains("not an IP address", link.LastError);
    }

    [Fact]
    public void Tcp_Link_To_A_Closed_Port_Fails_Softly()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop(); // nothing listens on the port anymore

        using var link = new TcpTelemetryLink("127.0.0.1", port, TimeSpan.FromSeconds(3));

        Assert.False(link.Open());
        Assert.Equal(LinkHealth.Down, link.Health);
        Assert.NotNull(link.LastError);
        Assert.False(link.Send("anything"));
    }

    // ----- UDP ---------------------------------------------------------------

    [Fact]
    public async Task Udp_Link_Receives_Datagrams_And_Sends_To_The_Remote()
    {
        using var peer = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        var peerPort = ((IPEndPoint)peer.Client.LocalEndPoint!).Port;

        using var link = new UdpTelemetryLink(0, "127.0.0.1", peerPort);
        var lines = new List<string>();
        link.LineReceived += (_, line) =>
        {
            lock (lines)
            {
                lines.Add(line);
            }
        };

        Assert.True(link.Open(), link.LastError);
        Assert.Equal(LinkHealth.Up, link.Health);
        Assert.True(link.BoundPort > 0);

        await peer.SendAsync(
            Encoding.ASCII.GetBytes("#CMD,2722,SIMP,C~\n"),
            "127.0.0.1",
            link.BoundPort);

        await WaitUntilAsync(() =>
        {
            lock (lines)
            {
                return lines.Count >= 1;
            }
        });
        lock (lines)
        {
            Assert.Equal("#CMD,2722,SIMP,C~", lines[0]);
        }

        Assert.True(link.Send("#CMD,2722,CX,ON~"));
        var reply = await peer.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("#CMD,2722,CX,ON~", Encoding.ASCII.GetString(reply.Buffer));

        Assert.True(link.Close());
        Assert.Equal(LinkHealth.Down, link.Health);
    }

    [Fact]
    public void Udp_Link_Without_A_Remote_Refuses_To_Send()
    {
        using var link = new UdpTelemetryLink(0);

        Assert.True(link.Open(), link.LastError);
        Assert.False(link.Send("x"));
        Assert.NotNull(link.LastError);
    }

    [Fact]
    public void Udp_Link_On_A_Bound_Port_Fails_Softly()
    {
        // Occupy a wildcard port, then make the link bind the same one.
        using var squatter = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
        var port = ((IPEndPoint)squatter.Client.LocalEndPoint!).Port;

        using var link = new UdpTelemetryLink(port);

        Assert.False(link.Open());
        Assert.Equal(LinkHealth.Down, link.Health);
        Assert.NotNull(link.LastError);
    }

    // ----- serial adapter ----------------------------------------------------

    [Fact]
    public void The_Serial_Adapter_Maps_The_Source_Into_The_Link_Contract()
    {
        var source = new FakeSerialSource();
        using var link = new SerialTelemetryLink(
            source, new SerialPortOptions { PortName = "COM9", BaudRate = 115200 });

        Assert.Equal("serial", link.Kind);
        Assert.False(link.IsConnected);
        Assert.Equal(LinkHealth.Down, link.Health);

        Assert.True(link.Open());
        Assert.True(source.IsConnected);
        Assert.True(link.IsConnected);
        Assert.Equal(LinkHealth.Up, link.Health);
        Assert.Equal("COM9 @ 115200", link.Description);

        var lines = new List<string>();
        var faults = new List<string>();
        link.LineReceived += (_, line) => lines.Add(line);
        link.Faulted += (_, message) => faults.Add(message);

        source.RaiseLine("abc");
        Assert.Equal(new[] { "abc" }, lines);

        Assert.True(link.Send("payload"));
        Assert.Equal(new[] { "payload" }, source.Sent);

        source.RaiseFault("cable yanked");
        Assert.Equal(new[] { "cable yanked" }, faults);

        link.Close();
        Assert.False(link.IsConnected);
        Assert.False(link.Send("after-close"));

        // Disposing the adapter unhooks but leaves the source alive for its owner.
        link.Dispose();
        source.RaiseLine("ignored");
        Assert.Single(lines);
        Assert.False(source.Disposed);
    }

    // ----- link manager ------------------------------------------------------

    [Fact]
    public void The_Manager_Opens_The_First_Link_That_Can_Open()
    {
        var primary = new FakeLink { Kind = "primary", OpenResult = false };
        var backup = new FakeLink { Kind = "backup" };
        using var manager = new LinkManager([primary, backup]);

        Assert.True(manager.Open());
        Assert.Same(backup, manager.Active);
        Assert.Equal(LinkHealth.Up, manager.Health);
        Assert.Equal(1, primary.OpenCount);
        Assert.Equal(1, backup.OpenCount);
    }

    [Fact]
    public void An_Active_Fault_Fails_Over_To_The_Backup()
    {
        var primary = new FakeLink { Kind = "primary" };
        var backup = new FakeLink { Kind = "backup" };
        using var manager = new LinkManager([primary, backup]);

        ITelemetryLink? changed = null;
        manager.ActiveChanged += (_, active) => changed = active;

        Assert.True(manager.Open());
        Assert.Same(primary, manager.Active);

        primary.RaiseFault("cable yanked");

        Assert.Same(backup, manager.Active);
        Assert.Same(backup, changed);
        Assert.Equal(1, backup.OpenCount);

        Assert.True(manager.Send("go"));
        Assert.Equal(new[] { "go" }, backup.Sent);
        Assert.Empty(primary.Sent);
    }

    [Fact]
    public void A_Fault_Without_A_Backup_Surfaces_The_Reason()
    {
        var only = new FakeLink { Kind = "only" };
        using var manager = new LinkManager([only]);

        string? fault = null;
        ITelemetryLink? changedTo = only;
        manager.Faulted += (_, message) => fault = message;
        manager.ActiveChanged += (_, active) => changedTo = active;

        Assert.True(manager.Open());
        only.RaiseFault("gone");

        Assert.Null(manager.Active);
        Assert.Null(changedTo);
        Assert.NotNull(fault);
        Assert.Contains("no backup link available", manager.LastError, StringComparison.Ordinal);
        Assert.Equal(LinkHealth.Down, manager.Health);
    }

    [Fact]
    public void Lines_From_The_Active_Link_Are_Relayed_And_Follow_The_Switch()
    {
        var primary = new FakeLink { Kind = "primary" };
        var backup = new FakeLink { Kind = "backup" };
        using var manager = new LinkManager([primary, backup]);

        var lines = new List<string>();
        manager.LineReceived += (_, line) => lines.Add(line);

        Assert.True(manager.Open());
        primary.RaiseLine("before-switch");
        primary.RaiseFault("reset");

        // The failed link's later lines (already torn down) are not relayed;
        // the backup's are.
        backup.RaiseLine("after-switch");

        Assert.Equal(new[] { "before-switch", "after-switch" }, lines);
    }

    [Fact]
    public void Open_Failure_Of_Every_Link_Reports_Each_Reason()
    {
        var a = new FakeLink { Kind = "a", OpenResult = false, LastError = "port busy" };
        var b = new FakeLink { Kind = "b", OpenResult = false, LastError = "host unreachable" };
        using var manager = new LinkManager([a, b]);

        Assert.False(manager.Open());
        Assert.Null(manager.Active);
        Assert.Contains("port busy", manager.LastError, StringComparison.Ordinal);
        Assert.Contains("host unreachable", manager.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public void Send_With_No_Active_Link_Returns_False()
    {
        var only = new FakeLink { Kind = "only" };
        using var manager = new LinkManager([only]);

        Assert.False(manager.Send("x"));
    }

    [Fact]
    public void An_Empty_Link_List_Is_Rejected_At_Construction()
        => Assert.Throws<ArgumentException>(() => new LinkManager([]));

    // ----- helpers -----------------------------------------------------------

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(20);
    }

    [Fact]
    public void Disconnect_During_A_Failover_Stays_Disconnected()
    {
        var primary = new FakeLink { Kind = "primary" };
        var backup = new FakeLink { Kind = "backup" };
        using var manager = new LinkManager([primary, backup]);
        Assert.True(manager.Open());
        backup.Opening = () => manager.Close();

        primary.RaiseFault("cable pulled");

        Assert.Null(manager.Active);
        Assert.False(backup.IsConnected);
    }

    private sealed class FakeLink : ITelemetryLink
    {
        public string Kind { get; init; } = "fake";

        public string Description => Kind;

        public LinkHealth Health { get; private set; } = LinkHealth.Down;

        public bool IsConnected => Health == LinkHealth.Up;

        public string? LastError { get; set; }

        public bool OpenResult { get; init; } = true;

        public int OpenCount { get; private set; }

        public List<string> Sent { get; } = new();

        public event EventHandler<string>? LineReceived;

        public event EventHandler<string>? Faulted;

        public Action? Opening { get; set; }

        public bool Open()
        {
            OpenCount++;
            Opening?.Invoke();
            if (!OpenResult)
            {
                LastError ??= $"{Kind} refused";
                return false;
            }

            Health = LinkHealth.Up;
            return true;
        }

        public bool Close()
        {
            Health = LinkHealth.Down;
            return true;
        }

        public bool Send(string data)
        {
            if (Health != LinkHealth.Up)
                return false;

            Sent.Add(data);
            return true;
        }

        public void RaiseLine(string line)
            => LineReceived?.Invoke(this, line);

        public void RaiseFault(string message)
            => Faulted?.Invoke(this, message);

        public void Dispose()
            => Close();
    }

    private sealed class FakeSerialSource : ISerialTelemetrySource
    {
        public event EventHandler<string>? LineReceived;

        public event EventHandler<string>? Faulted;

        public bool IsConnected { get; private set; }

        public string? ActivePortName => IsConnected ? "COM9" : null;

        public string? LastError { get; private set; }

        public bool Disposed { get; private set; }

        public List<string> Sent { get; } = new();

        public IReadOnlyList<string> RefreshPorts() => ["COM9"];

        public bool Connect(SerialPortOptions options)
        {
            IsConnected = true;
            return true;
        }

        public void Disconnect()
            => IsConnected = false;

        public bool Restart(SerialPortOptions options)
            => Connect(options);

        public bool Send(string data)
        {
            if (!IsConnected)
                return false;

            Sent.Add(data);
            return true;
        }

        public void RaiseLine(string line)
            => LineReceived?.Invoke(this, line);

        public void RaiseFault(string message)
            => Faulted?.Invoke(this, message);

        public void Dispose()
        {
            Disposed = true;
            IsConnected = false;
        }
    }
}
