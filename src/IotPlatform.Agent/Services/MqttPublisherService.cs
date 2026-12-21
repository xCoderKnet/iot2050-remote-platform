using MQTTnet;
using MQTTnet.Protocol;

namespace IotPlatform.Agent.Services;

/// <summary>Tampondaki mesajları merkez MQTT broker'ına gönderir; başarılı olanları tampondan siler.</summary>
public sealed class MqttPublisherService(IdentityStore identity, Outbox outbox, ILogger<MqttPublisherService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var id = await identity.GetAsync(stoppingToken);
        var factory = new MqttClientFactory();
        using var client = factory.CreateMqttClient();

        var builder = new MqttClientOptionsBuilder()
            .WithTcpServer(id.Mqtt.Host, id.Mqtt.Port)
            .WithCredentials(id.Mqtt.Username, id.Mqtt.Password)
            .WithClientId(id.Mqtt.Username)
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30));
        if (id.Mqtt.UseTls) builder = builder.WithTlsOptions(o => o.UseTls());
        var options = builder.Build();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!client.IsConnected)
                {
                    await client.ConnectAsync(options, stoppingToken);
                    log.LogInformation("MQTT bağlandı: {Host}:{Port}", id.Mqtt.Host, id.Mqtt.Port);
                }

                var batch = outbox.Peek(200);
                if (batch.Count == 0) { await Task.Delay(500, stoppingToken); continue; }

                foreach (var msg in batch)
                {
                    var result = await client.PublishAsync(new MqttApplicationMessageBuilder()
                        .WithTopic(msg.Topic)
                        .WithPayload(msg.Payload)
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                        .Build(), stoppingToken);
                    if (!result.IsSuccess) throw new InvalidOperationException($"Yayın reddedildi: {result.ReasonCode}");
                    outbox.Remove(msg.Id);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                log.LogWarning("MQTT gönderimi başarısız ({Count} mesaj tamponda): {Message}", outbox.Count(), ex.Message);
                try { await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken); } catch (OperationCanceledException) { break; }
            }
        }
        if (client.IsConnected) await client.DisconnectAsync();
    }
}
