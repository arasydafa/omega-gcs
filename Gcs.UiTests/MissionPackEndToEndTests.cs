using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Gcs.Core.Commands;
using Gcs.Core.Models;
using Gcs.Core.Profile;
using Gcs.Core.Storage;
using Gcs.Logging;
using Gcs.Transport.Links;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Gcs.UiTests;

/// <summary>
/// The acceptance test for "a second mission needs no code": each shipped pack is loaded
/// from disk into the app service and run over a loopback link, from the frames coming in
/// to the exact bytes going out, the recorded session and its replay.
/// </summary>
public sealed class MissionPackEndToEndTests : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly GcsAppServices _services = new();
    private readonly string _sessions = Directory.CreateTempSubdirectory("omega-e2e-").FullName;
    private TcpClient? _vehicle;

    public MissionPackEndToEndTests()
    {
        _listener.Start();
        Assert.True(_services.Save(_services.Settings with
        {
            TeamId = 1000,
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
    public void The_CanSat_Pack_Flies_Records_And_Replays()
    {
        MissionProfile pack = Load("cansat-2027.json");
        const string container = "1000C,12.3,7,2,F,101.5,100100,25.1,7.4,120,0x0,ASCENT,CXON";
        const string pocketQube =
            "1000P,F,12.5,3,2,99.5,24.0,100120,3.9,80,10:11:12,120.0,37.2,-80.4,9," +
            "0.1,0.2,0.3,0.001,0.002,9.810,10,20,30,4.10,4.05,0x3,CXON,0.5,42";

        string csv = Path.Combine(_sessions, "flight-csv");
        Assert.True(_services.CsvLogger.Start(CsvLogKind.Container));
        _services.SetLogDirectory(csv);

        FlightSessionEntry session = Fly(container, pocketQube);

        _services.SetLogDirectory(null);
        foreach (string file in new[] { "Flight_1000C.csv", "Flight_1000P.csv" })
            Assert.Equal(2, File.ReadAllLines(Path.Combine(csv, file)).Length);

        // A new echo from the PocketQube alone confirms a command, with its own baseline.
        _services.Commands.RecordSent(
            "CX OFF", "CMD,1000,CX,OFF", 1, 7, DateTimeOffset.UtcNow, "CXON", "F",
            _services.SecondaryBaselines());
        _vehicle!.GetStream().Write(Encoding.ASCII.GetBytes(
            pocketQube.Replace(",F,12.5,3,", ",F,13.0,4,").Replace("CXON", "CXOFF") + "\r\n"));
        Assert.True(SpinWait.SpinUntil(
            () => _services.Commands.Entries[0].State == CommandOutcomeState.Confirmed, TimeSpan.FromSeconds(10)));
        Assert.Equal("telemetry CMD echo from pocketqube", _services.Commands.Entries[0].Evidence);

        // Two sends of one command arrive as two lines, not one run-on string.
        CommandDefinition command = pack.Commands.Single(entry => entry.Id == "flightOn");
        string wire = pack.Wire.Frame(command.Render("1000", new Dictionary<string, string>()));
        Assert.True(_services.SendToSerial(wire));
        Assert.True(_services.SendToSerial(wire));
        Assert.Equal("CMD,1000,CX,ON\r\nCMD,1000,CX,ON\r\n", Receive(32));

        Import("101325");
        Assert.True(_services.StartSimulation(_ => true), _services.SimulationError);
        Assert.Equal("CMD,1000,SIMP,101325\r\n", Receive(22));

        // Preflight reads the position from the second source.
        Assert.Equal("pocketqube", _services.LastPositionPacket!.Stream);

        SessionTrackPoint point = Assert.Single(FlightSessionRecorder.ReadTrack(session.TrackPath));
        Assert.Equal(37.2, point.Latitude);
        Assert.Equal(-80.4, point.Longitude);
        AssertReplays(session, frames: 2, primary: 1);
    }

    [Fact]
    public void A_Flight_Session_Moves_The_Csv_Logs_Into_Its_Folder_And_Back()
    {
        Load("cansat-2027.json");
        Assert.True(_services.ConnectLink());
        Assert.True(SpinWait.SpinUntil(() => _services.LinkConnected, TimeSpan.FromSeconds(10)));
        _vehicle = _listener.AcceptTcpClient();
        Assert.True(_services.CsvLogger.Start(CsvLogKind.Container));

        // The same calls Start flight and End flight make.
        SessionsViewModel sessions = new MainViewModel(_services, new UiSmokeTests.NoDialogs()).Sessions;
        Assert.True(sessions.StartSession(), sessions.Error);
        string flight = _services.CsvLogger.Options.Directory;
        Assert.EndsWith(FlightCsvExport.FolderName, flight);
        SendContainer(1);

        sessions.StopSession();
        Assert.Equal(GcsDataPaths.LogDataDirectory, _services.CsvLogger.Options.Directory);
        SendContainer(2);

        string[] rows = ReadShared(Directory.GetFiles(flight, "Flight_*C.csv").Single());
        Assert.Equal(2, rows.Length);
        Assert.Contains("1000C,1.0,", rows[1]);
        System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();

        void SendContainer(int count)
        {
            int before = 0;
            void Count(object? sender, TelemetryPacket packet) => Interlocked.Increment(ref before);
            _services.StreamFrameAccepted += Count;
            _vehicle!.GetStream().Write(Encoding.ASCII.GetBytes(
                $"1000C,{count}.0,{count},2,F,101.5,100100,25.1,7.4,120,0x0,ASCENT,CXON\r\n"));
            Assert.True(SpinWait.SpinUntil(() => Volatile.Read(ref before) == 1, TimeSpan.FromSeconds(10)));
            _services.StreamFrameAccepted -= Count;
        }

        static string[] ReadShared(string path)
        {
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(file);
            return reader.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        }
    }

    [Fact]
    public void The_Rocket_Pack_Flies_Records_And_Replays()
    {
        MissionProfile pack = Load("rocket-example.json");

        FlightSessionEntry session = Fly(
            "$12.5;40;BOOST;310.2;88.1;35.0;-6.9;107.6;11;7.9",
            "$13.5;41;COAST;402.0;70.0;-9.0;-6.901;107.601;11;7.9");

        string arm = pack.Wire.Frame(pack.Commands[0].Render("1000", new Dictionary<string, string>()));
        Assert.True(_services.SendToSerial(arm));
        Assert.True(_services.SendToSerial(arm));
        Assert.Equal("$ARM\r\n$ARM\r\n", Receive(12));

        Assert.Equal(2, FlightSessionRecorder.ReadTrack(session.TrackPath).Count);
        AssertReplays(session, frames: 2, primary: 2);
    }

    private MissionProfile Load(string file)
    {
        var loader = new ProfileLoader();
        MissionProfile? pack = loader.FromJson(File.ReadAllText(
            Path.Combine(AppContext.BaseDirectory, ProfileCatalog.FolderName, file)));
        Assert.True(pack is not null, loader.LastError);
        Assert.True(_services.ApplyProfile(pack!, null));
        return pack!;
    }

    /// <summary>Records a session while the vehicle sends the given frames.</summary>
    private FlightSessionEntry Fly(params string[] frames)
    {
        Assert.True(_services.ConnectLink());
        Assert.True(SpinWait.SpinUntil(() => _services.LinkConnected, TimeSpan.FromSeconds(10)));
        _vehicle = _listener.AcceptTcpClient();

        Assert.True(_services.SessionRecorder.Start(new FlightSessionOptions { Directory = _sessions }));
        int received = 0;
        _services.StreamFrameAccepted += Count;
        _vehicle.GetStream().Write(Encoding.ASCII.GetBytes(string.Concat(frames.Select(line => line + "\r\n"))));
        Assert.True(SpinWait.SpinUntil(
            () => Volatile.Read(ref received) == frames.Length, TimeSpan.FromSeconds(10)));
        _services.StreamFrameAccepted -= Count;
        _services.SessionRecorder.Stop();

        return Assert.Single(FlightSessionRecorder.LoadSessions(_sessions));

        void Count(object? sender, TelemetryPacket packet) => Interlocked.Increment(ref received);
    }

    private void AssertReplays(FlightSessionEntry session, int frames, int primary)
    {
        int all = 0;
        int main = 0;
        _services.StreamFrameAccepted += (_, _) => all++;
        _services.FrameAccepted += (_, _) => main++;

        IReadOnlyList<SessionFrame> recorded = FlightSessionRecorder.LoadFrames(session.FramesPath, out string? error);
        Assert.True(error is null, error);
        foreach (SessionFrame frame in recorded)
            Assert.True(_services.ApplyReplayLine(frame.Line, 1000), frame.Line);

        Assert.Equal(frames, all);
        Assert.Equal(primary, main);
    }

    private void Import(string line)
    {
        string path = Path.Combine(GcsDataPaths.Root, Guid.NewGuid().ToString("N") + ".csv");
        File.WriteAllLines(path, [line]);
        Assert.True(_services.ImportSimulationCsv(path), _services.SimulationError);
    }

    private string Receive(int length)
    {
        NetworkStream stream = _vehicle!.GetStream();
        var text = new StringBuilder();
        var buffer = new byte[256];
        var clock = Stopwatch.StartNew();

        while (clock.Elapsed < TimeSpan.FromSeconds(8) && text.Length < length)
        {
            if (!stream.DataAvailable)
            {
                Thread.Sleep(25);
                continue;
            }

            int read = stream.Read(buffer, 0, Math.Min(buffer.Length, length - text.Length));
            text.Append(Encoding.ASCII.GetString(buffer, 0, read));
        }

        return text.ToString();
    }
}
