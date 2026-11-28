using System.Text;
using MQTTnet;
using MQTTnet.Protocol;

namespace Gcs.Transport.Mqtt;

/// <summary>
/// Production transport built on MQTTnet. The client is reused across connections and all
/// calls must stay sequential (MQTTnet forbids concurrent connect/publish/disconnect),
/// which <see cref="MqttTelemetryPublisher"/> guarantees by funneling everything through a
/// single background worker.
/// </summary>
public sealed class MqttnetTransport : IMqttTransport
{
    private readonly MqttClientFactory _factory = new();
    private IMqttClient? _client;

    private IMqttClient Client => _client ??= _factory.CreateMqttClient();

    public bool IsConnected => _client?.IsConnected == true;

    public async Task ConnectAsync(MqttOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (string.IsNullOrWhiteSpace(options.Host))
            throw new InvalidOperationException("MQTT broker host is empty.");

        var builder = _factory.CreateClientOptionsBuilder()
            .WithTcpServer(options.Host, options.Port)
            .WithClientId(options.EffectiveClientId)
            .WithTimeout(options.ConnectTimeout)
            .WithCleanStart(true);

        if (!string.IsNullOrWhiteSpace(options.Username))
            builder = builder.WithCredentials(options.Username, options.Password);

        if (options.UseTls)
            builder = builder.WithTlsOptions(tls => tls.UseTls());

        await Client.ConnectAsync(builder.Build(), cancellationToken).ConfigureAwait(false);
    }

    public async Task PublishAsync(string topic, string payload, CancellationToken cancellationToken = default)
    {
        if (_client is null || !_client.IsConnected)
            throw new InvalidOperationException("MQTT client is not connected.");

        var message = _factory.CreateApplicationMessageBuilder()
            .WithTopic(topic)
            .WithPayload(Encoding.UTF8.GetBytes(payload))
            .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
            .WithRetainFlag(false)
            .Build();

        await _client.PublishAsync(message, cancellationToken).ConfigureAwait(false);
    }

    public async Task DisconnectAsync(CancellationToken cancellationToken = default)
    {
        IMqttClient? client = _client;
        _client = null;

        if (client is not { IsConnected: true })
            return;

        try
        {
            await client.DisconnectAsync(new MqttClientDisconnectOptions(), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Broker already gone: the socket drop is the same outcome.
        }
    }

    public ValueTask DisposeAsync() => new(DisconnectAsync());
}
