using System.Diagnostics;
using Gcs.Transport.Mqtt;

namespace Gcs.Tests;

/// <summary>
/// The MQTT pipeline (queue -> background worker -> transport) without needing a broker.
/// </summary>
public class MqttPublisherTests
{
    [Theory]
    [InlineData(2722, "teams/2722")]
    [InlineData(1234, "teams/1234")]
    public void The_Topic_Is_Derived_From_The_TeamId(int teamId, string expected)
    {
        var options = new MqttOptions { TeamId = teamId };

        Assert.Equal(expected, options.Topic);
    }

    [Fact]
    public void Credentials_And_Team_Survive_A_Json_Round_Trip()
    {
        var options = new MqttOptions
        {
            Enabled = true,
            Host = "10.0.0.5",
            Port = 1884,
            Username = "2722",
            Password = "test-password",
            TeamId = 2722,
        };

        var restored = MqttOptions.FromJson(options.ToJson());

        Assert.Equal(options, restored);
        Assert.DoesNotContain("\"topic\"", options.ToJson(), StringComparison.Ordinal); // derived, not stored
    }

    [Fact]
    public void Disabled_Mqtt_Never_Connects_And_Counts_Drops()
    {
        var transport = new FakeMqttTransport();
        var publisher = new MqttTelemetryPublisher(new MqttOptions { Enabled = false }, transport);

        Assert.False(publisher.Start());
        Assert.False(publisher.Publish("2722,15:00:10"));

        Assert.Equal(0, transport.ConnectCount);
        Assert.Equal(1, publisher.DroppedCount);
        Assert.False(publisher.IsRunning);
    }

    [Fact]
    public async Task Queued_Frames_Are_Published_In_Order_To_The_Auto_Topic()
    {
        var transport = new FakeMqttTransport();
        var publisher = new MqttTelemetryPublisher(new MqttOptions { Enabled = true, TeamId = 2722 }, transport);

        Assert.True(publisher.Start());
        Assert.True(publisher.Publish("frame-1"));
        Assert.True(publisher.Publish("frame-2"));
        Assert.True(publisher.Publish("frame-3"));

        // The worker publishes from the queue on its own thread; wait (generously) until
        // the frames are out, otherwise StopAsync races the drain on a loaded machine.
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (publisher.PublishedCount < 3 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        await publisher.StopAsync();

        Assert.Equal(3, publisher.PublishedCount);
        Assert.Equal(0, publisher.DroppedCount);
        Assert.Equal(new[] { "frame-1", "frame-2", "frame-3" },
            transport.Published.Select(static p => p.Payload));
        Assert.All(transport.Published, static p => Assert.Equal("teams/2722", p.Topic));
        Assert.True(transport.IsConnected is false);
        Assert.True(transport.ConnectCount >= 1);
        Assert.True(transport.DisconnectCount >= 1);
    }

    [Fact]
    public async Task Publishing_Is_Never_Blocked_By_A_Slow_Broker()
    {
        var transport = new FakeMqttTransport { HoldConnect = true };
        var publisher = new MqttTelemetryPublisher(new MqttOptions { Enabled = true }, transport);

        Assert.True(publisher.Start());

        // The worker is parked inside ConnectAsync; Publish must still answer immediately.
        var stopwatch = Stopwatch.StartNew();
        bool accepted = publisher.Publish("frame-1");
        stopwatch.Stop();

        Assert.True(accepted);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"Publish took {stopwatch.Elapsed}");
        Assert.Empty(transport.Published); // nothing can be sent until the broker answers

        transport.ReleaseConnect();
        await publisher.StopAsync();

        Assert.Equal(1, publisher.PublishedCount);
    }

    [Fact]
    public async Task An_Unreachable_Broker_Faults_Once_And_Keeps_Retrying()
    {
        var transport = new FakeMqttTransport
        {
            ConnectFailure = new InvalidOperationException("broker down"),
        };
        var publisher = new MqttTelemetryPublisher(
            new MqttOptions { Enabled = true }, transport, _ => TimeSpan.FromMilliseconds(10));
        var messages = new System.Collections.Concurrent.ConcurrentQueue<string>();
        publisher.Faulted += (_, message) => messages.Enqueue(message);

        Assert.True(publisher.Start());
        Assert.True(publisher.Publish("frame-1"));
        await Until(() => transport.ConnectCount >= 3);

        Assert.Equal("broker down", Assert.Single(messages));
        Assert.True(publisher.IsRunning);
        Assert.False(publisher.IsConnected);

        await publisher.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(publisher.IsRunning);
        Assert.Equal(1, publisher.DroppedCount);
    }

    [Fact]
    public async Task Queued_Frames_Go_Out_When_The_Broker_Comes_Back()
    {
        var transport = new FakeMqttTransport
        {
            ConnectFailure = new InvalidOperationException("broker down"),
        };
        var publisher = new MqttTelemetryPublisher(
            new MqttOptions { Enabled = true }, transport, _ => TimeSpan.FromMilliseconds(10));
        int recovered = 0;
        publisher.Recovered += (_, _) => Interlocked.Increment(ref recovered);

        Assert.True(publisher.Start());
        Assert.True(publisher.Publish("frame-1"));
        await Until(() => transport.ConnectCount >= 2);
        transport.ConnectFailure = null;
        await Until(() => publisher.PublishedCount == 1);

        Assert.Equal(1, recovered);
        Assert.True(publisher.IsConnected);
        await publisher.StopAsync();
    }

    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
            await Task.Delay(10);
        Assert.True(condition(), "Condition was not reached in time.");
    }

    [Fact]
    public async Task Publish_After_Stop_Is_Dropped()
    {
        var transport = new FakeMqttTransport();
        var publisher = new MqttTelemetryPublisher(new MqttOptions { Enabled = true }, transport);

        Assert.True(publisher.Start());
        await publisher.StopAsync();

        Assert.False(publisher.Publish("frame-1"));
        Assert.Equal(1, publisher.DroppedCount);
        Assert.Empty(transport.Published);

        await publisher.DisposeAsync();
    }

    private sealed class FakeMqttTransport : IMqttTransport
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public bool HoldConnect { get; init; }

        public Exception? ConnectFailure { get; set; }

        public bool IsConnected { get; private set; }

        public int ConnectCount { get; private set; }

        public int DisconnectCount { get; private set; }

        public List<(string Topic, string Payload)> Published { get; } = new();

        public void ReleaseConnect() => _release.TrySetResult();

        public async Task ConnectAsync(MqttOptions options, CancellationToken cancellationToken = default)
        {
            ConnectCount++;

            if (HoldConnect)
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);

            if (ConnectFailure is not null)
                throw ConnectFailure;

            IsConnected = true;
        }

        public Task PublishAsync(string topic, string payload, CancellationToken cancellationToken = default)
        {
            Published.Add((topic, payload));
            return Task.CompletedTask;
        }

        public Task DisconnectAsync(CancellationToken cancellationToken = default)
        {
            DisconnectCount++;
            IsConnected = false;
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => new(DisconnectAsync());
    }
}
