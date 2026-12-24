using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using Gcs.Core.Models;
using Gcs.Core.Profile;
using Gcs.Logging;
using Gcs.Transport.Links;
using Omega_Ground_Control_Station.Services;
using Omega_Ground_Control_Station.ViewModels;

namespace Gcs.UiTests;

/// <summary>
/// A two-source mission through the whole app service: frames arrive on a loopback TCP
/// link, the first stream drives the station and every stream gets its own CSV file.
/// </summary>
public sealed class StreamPipelineTests : IDisposable
{
    private const string Json = """
        {
          "version": 1,
          "name": "pipeline",
          "wire": { "header": "", "footer": "", "requireFieldCount": 0 },
          "streams": [
            {
              "name": "container", "matchIndex": 0, "matchEquals": "C",
              "exportFile": "Pipeline_{team}C.csv",
              "fields": [
                { "name": "KIND", "index": 0 },
                { "name": "COUNT", "index": 1, "type": "int", "role": "packetCount" },
                { "name": "ALT", "index": 2, "type": "double", "role": "altitude" }
              ]
            },
            {
              "name": "payload", "matchIndex": 0, "matchEquals": "P",
              "exportFile": "Pipeline_{team}P.csv",
              "fields": [
                { "name": "KIND", "index": 0 },
                { "name": "COUNT", "index": 1, "type": "int", "role": "packetCount" },
                { "name": "ACCEL", "index": 2, "type": "double" }
              ]
            }
          ]
        }
        """;

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly GcsAppServices _services = new();
    private readonly MissionProfile _profile;

    public StreamPipelineTests()
    {
        _listener.Start();
        var loader = new ProfileLoader();
        _profile = loader.FromJson(Json) ?? throw new InvalidOperationException(loader.LastError);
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
        Assert.True(_services.ApplyProfile(_profile, null));
    }

    public void Dispose()
    {
        _services.Dispose();
        _listener.Stop();
    }

    [Fact]
    public void Only_The_First_Stream_Drives_The_Station_And_Each_Gets_A_File()
    {
        string containerFile = _services.CsvLogger.StreamFilePath(_profile.Streams[0]);
        string payloadFile = _services.CsvLogger.StreamFilePath(_profile.Streams[1]);
        File.Delete(containerFile);
        File.Delete(payloadFile);
        Assert.True(_services.CsvLogger.Start(CsvLogKind.Container));
        using var streams = new StreamsViewModel(_services);

        var primary = new List<TelemetryPacket>();
        int all = 0;
        _services.FrameAccepted += (_, packet) => primary.Add(packet);
        var every = new List<TelemetryPacket>();
        _services.StreamFrameAccepted += (_, packet) =>
        {
            every.Add(packet);
            Interlocked.Increment(ref all);
        };

        var rejected = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var lines = new System.Collections.Concurrent.ConcurrentQueue<string>();
        _services.FrameRejected += (_, result) => rejected.Enqueue($"{result.Error} {result.RawLine}");
        _services.LineReceived += (_, line) => lines.Enqueue(line);

        Assert.True(_services.ConnectLink());
        using TcpClient vehicle = _listener.AcceptTcpClient();

        // Each source counts on its own: mixed counters would read as packet loss.
        byte[] frames = Encoding.ASCII.GetBytes("C,1,10\r\nP,500,9.8\r\nC,2,11\r\nP,501,9.7\r\nC,3,\r\n");
        vehicle.GetStream().Write(frames);

        Assert.True(
            SpinWait.SpinUntil(() => Volatile.Read(ref all) == 5, TimeSpan.FromSeconds(10)),
            $"Got {all} stream frames; rejected: {string.Join(" | ", rejected)}; lines: {string.Join(" | ", lines)}; " +
            $"profile: {_services.Profile.Name}; link up: {_services.LinkConnected}; " +
            $"pool threads: {ThreadPool.ThreadCount}, queued: {ThreadPool.PendingWorkItemCount}, " +
            $"done: {ThreadPool.CompletedWorkItemCount}");
        _services.CsvLogger.Stop(CsvLogKind.Container);

        // No dispatcher runs here, so hand the cards their frames directly.
        foreach (TelemetryPacket packet in every)
            streams.Apply(packet);

        Assert.Equal(["container", "payload"], streams.Streams.Select(card => card.Name));
        Assert.Equal(["C", "3", "—"], streams.Streams[0].Rows.Select(row => row.Value));
        Assert.Equal(["P", "501", "9.7"], streams.Streams[1].Rows.Select(row => row.Value));
        Assert.Equal(3, primary.Count);
        Assert.All(primary, packet => Assert.Equal("container", packet.Stream));
        Assert.Equal(3, _services.LastLivePacket!.Container.PacketCount);
        Assert.Equal(0, _services.Sequence.Snapshot.TotalMissingFrames);
        Assert.Equal(0, _services.Sequence.Snapshot.Gaps);
        Assert.Equal(0, _services.Sequence.Snapshot.Resets);
        Assert.Equal(["KIND,COUNT,ALT", "C,1,10", "C,2,11", "C,3,"], File.ReadAllLines(containerFile));
        Assert.Equal(["KIND,COUNT,ACCEL", "P,500,9.8", "P,501,9.7"], File.ReadAllLines(payloadFile));
    }
}
