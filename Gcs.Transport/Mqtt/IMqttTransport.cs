namespace Gcs.Transport.Mqtt;

/// <summary>
/// Thin seam over the MQTT client so the publishing pipeline can be tested without a
/// broker. <see cref="MqttnetTransport"/> is the production implementation.
/// </summary>
public interface IMqttTransport : IAsyncDisposable
{
    bool IsConnected { get; }

    Task ConnectAsync(MqttOptions options, CancellationToken cancellationToken = default);

    Task PublishAsync(string topic, string payload, CancellationToken cancellationToken = default);

    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
