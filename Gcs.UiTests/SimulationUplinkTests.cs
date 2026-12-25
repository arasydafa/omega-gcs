using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Gcs.Core.Profile;
using Gcs.Core.Storage;
using Gcs.Transport.Links;
using Omega_Ground_Control_Station.Services;

namespace Gcs.UiTests;

/// <summary>
/// The app service against a real loopback TCP link: what actually reaches the other
/// end of the wire when a simulation replay runs.
/// </summary>
public sealed class SimulationUplinkTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly GcsAppServices _services = new();
    private TcpClient? _vehicle;

    public SimulationUplinkTests()
    {
        _listener.Start();
        Assert.True(_services.Save(_services.Settings with
        {
            AutoConnect = false,
            AutoReconnect = false,
            Link = new LinkOptions
            {
                Kind = LinkOptions.TcpKind,
                TcpHost = "127.0.0.1",
                TcpPort = ((IPEndPoint)_listener.LocalEndpoint).Port,
            },
        }));
    }

    public void Dispose()
    {
        _services.Dispose();
        _vehicle?.Dispose();
        _listener.Stop();
    }

    [Fact]
    public void Nothing_Reaches_The_Vehicle_Until_The_Operator_Approves()
    {
        Import("CMD,$,SIMP,101325", "CMD,$,SIMP,101000");
        Connect();

        Assert.False(_services.StartSimulation(_ => false));

        Assert.Equal(string.Empty, Receive(TimeSpan.FromSeconds(2.5), until: "SIMP"));
    }

    [Fact]
    public void An_Approved_Replay_Sends_The_Pressure_Values()
    {
        Import("CMD,$,SIMP,101325", "CMD,$,SIMP,101000");
        Connect();

        Assert.True(_services.StartSimulation(_ => true), _services.SimulationError);

        string wire = Receive(TimeSpan.FromSeconds(8), until: "101000");
        Assert.Contains("SIMP,101325~", wire);
        Assert.Contains("SIMP,101000~", wire);
    }

    [Fact]
    public void A_Profile_Chooses_How_A_Simulated_Value_Is_Sent()
    {
        Assert.True(_services.ApplyProfile(
            LegacyMissionProfile.Create() with
            {
                SimulationCommand = "SIM;PRESSURE,{value}",
                Wire = LegacyMissionProfile.Create().Wire with { Header = "<", Footer = ">" },
            },
            null));
        Import("101325", "101000");
        Connect();

        Assert.True(_services.StartSimulation(_ => true), _services.SimulationError);

        Assert.Contains("<SIM;PRESSURE,101325>", Receive(TimeSpan.FromSeconds(8), until: "101325>"));
    }

    [Fact]
    public void The_Laptop_Stays_Awake_Only_While_Connected()
    {
        Assert.False(_services.KeepsAwake);
        Connect();
        Assert.True(_services.KeepsAwake);

        _services.DisconnectLink();

        Assert.False(_services.KeepsAwake);
    }

    [Fact]
    public void A_Telemetry_File_Is_Refused_While_Connected()
    {
        Import("a,b,c,d", "2722,00:00:01,0001,C,F");
        Connect();
        bool asked = false;

        Assert.False(_services.StartSimulation(_ => asked = true));

        Assert.False(asked);
        Assert.Equal(string.Empty, Receive(TimeSpan.FromSeconds(2.5), until: "SIMP"));
    }

    [Fact]
    public void A_Replay_Started_Offline_Does_Not_Transmit_When_The_Link_Connects()
    {
        Import("101325", "101200", "101100", "101000", "100900", "100800");
        Assert.True(_services.StartSimulation(), _services.SimulationError);

        Connect();

        Assert.Equal(string.Empty, Receive(TimeSpan.FromSeconds(3), until: "SIMP"));
        Assert.True(_services.Replay.IsPaused);
    }

    private void Import(params string[] lines)
    {
        string path = Path.Combine(GcsDataPaths.Root, Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllLines(path, lines);
        Assert.True(_services.ImportSimulationCsv(path), _services.SimulationError);
    }

    private void Connect()
    {
        Assert.True(_services.ConnectLink());
        Assert.True(SpinWait.SpinUntil(() => _services.LinkConnected, TimeSpan.FromSeconds(10)));
        _vehicle = _listener.AcceptTcpClient();
    }

    private string Receive(TimeSpan limit, string until)
    {
        NetworkStream stream = _vehicle!.GetStream();
        var text = new StringBuilder();
        var buffer = new byte[1024];
        var clock = Stopwatch.StartNew();

        while (clock.Elapsed < limit && !text.ToString().Contains(until, StringComparison.Ordinal))
        {
            if (!stream.DataAvailable)
            {
                Thread.Sleep(50);
                continue;
            }

            int read = stream.Read(buffer, 0, buffer.Length);
            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        return text.ToString();
    }
}
