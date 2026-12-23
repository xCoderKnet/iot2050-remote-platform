using System.Collections.Concurrent;
using System.Text.Json;
using IotPlatform.Contracts;
using IotPlatform.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using MQTTnet;

namespace IotPlatform.Web.Services;

/// <summary>Canlı ekranlar için yeni veri bildirimi.</summary>
public sealed class TelemetryNotifier
{
    public event Action<Guid>? MachineUpdated;
    public void Publish(Guid machineId) => MachineUpdated?.Invoke(machineId);
}

/// <summary>Gelen telemetri paketlerini veritabanına yazar.</summary>
public sealed class TelemetryStore(IServiceScopeFactory scopes, TelemetryNotifier notifier, LiveTelemetry live, IOptions<MqttIngestOptions> options,
    TimeProvider clock, ILogger<TelemetryStore> log)
{
    private readonly ConcurrentDictionary<(Guid, string), DateTimeOffset> _lastHistory = new();
    private readonly ConcurrentDictionary<Guid, Guid> _machineDevice = new();
    private readonly TimeSpan _historyInterval = TimeSpan.FromSeconds(Math.Max(1, options.Value.HistoryIntervalSeconds));

    public static bool TryParseTopic(string topic, out Guid deviceId, out Guid machineId)
    {
        deviceId = machineId = Guid.Empty;
        var parts = topic.Split('/');
        return parts.Length == 3 && parts[0] == "iot"
               && Guid.TryParseExact(parts[1], "N", out deviceId)
               && Guid.TryParseExact(parts[2], "N", out machineId);
    }

    public async Task HandleAsync(string topic, string payload, CancellationToken ct = default)
    {
        if (!TryParseTopic(topic, out var deviceId, out var machineId)) return;

        TelemetryMessage? msg;
        try { msg = JsonSerializer.Deserialize<TelemetryMessage>(payload, JsonSerializerOptions.Web); }
        catch (JsonException) { log.LogDebug("Geçersiz telemetri: {Topic}", topic); return; }
        if (msg?.Values is null || msg.Values.Count == 0) return;

        using var scope = scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Makine gerçekten bu cihaza mı ait? (başka cihazın konusuna yazmayı engeller)
        if (!_machineDevice.TryGetValue(machineId, out var owner))
        {
            owner = await db.Machines.Where(m => m.Id == machineId).Select(m => m.DeviceId).FirstOrDefaultAsync(ct);
            if (owner == Guid.Empty) return;
            _machineDevice[machineId] = owner;
        }
        if (owner != deviceId) { log.LogWarning("Makine {Machine} cihaz {Device}'a ait değil.", machineId, deviceId); return; }

        var ts = msg.Ts > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(msg.Ts) : clock.GetUtcNow();
        live.Publish(machineId, ts.ToUnixTimeMilliseconds(), msg.Values, clock.GetUtcNow());
        var latest = await db.TagLatestValues.Where(v => v.MachineId == machineId).ToDictionaryAsync(v => v.TagName, ct);

        foreach (var (name, raw) in msg.Values)
        {
            var json = raw is JsonElement el ? el.GetRawText() : JsonSerializer.Serialize(raw);
            if (latest.TryGetValue(name, out var row)) { row.ValueJson = json; row.Timestamp = ts; }
            else db.TagLatestValues.Add(new TagLatestValue { MachineId = machineId, TagName = name, ValueJson = json, Timestamp = ts });

            if (TryNumber(raw, out var number))
            {
                var key = (machineId, name);
                if (!_lastHistory.TryGetValue(key, out var last) || ts - last >= _historyInterval)
                {
                    db.TagSamples.Add(new TagSample { MachineId = machineId, TagName = name, Timestamp = ts, Value = number });
                    _lastHistory[key] = ts;
                }
            }
        }
        await db.SaveChangesAsync(ct);
        notifier.Publish(machineId);
    }

    public static bool TryNumber(object? raw, out double value)
    {
        value = 0;
        switch (raw)
        {
            case JsonElement { ValueKind: JsonValueKind.Number } n: value = n.GetDouble(); return true;
            case JsonElement { ValueKind: JsonValueKind.True }: value = 1; return true;
            case JsonElement { ValueKind: JsonValueKind.False }: value = 0; return true;
            case bool b: value = b ? 1 : 0; return true;
            case IConvertible c when raw is not string:
                try { value = c.ToDouble(null); return true; } catch { return false; }
            default: return false;
        }
    }
}

/// <summary>Merkez MQTT broker'ına abone olur (iot/+/+) ve gelen veriyi kaydeder.</summary>
public sealed class MqttIngestionService(TelemetryStore store, IOptions<MqttIngestOptions> options, ILogger<MqttIngestionService> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var o = options.Value;
        if (!o.Enabled) { log.LogInformation("MQTT veri alımı kapalı (MqttIngest:Enabled=false)."); return; }

        var factory = new MqttClientFactory();
        using var client = factory.CreateMqttClient();
        client.ApplicationMessageReceivedAsync += async e =>
        {
            try { await store.HandleAsync(e.ApplicationMessage.Topic, e.ApplicationMessage.ConvertPayloadToString(), stoppingToken); }
            catch (Exception ex) { log.LogError(ex, "Telemetri işlenemedi: {Topic}", e.ApplicationMessage.Topic); }
        };

        var clientOptions = new MqttClientOptionsBuilder()
            .WithTcpServer(o.Host, o.Port)
            .WithCredentials(o.Username, o.Password)
            .WithClientId("iotplatform-ingest")
            .WithCleanSession(false)
            .WithSessionExpiryInterval(3600)
            .Build();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!client.IsConnected)
                {
                    await client.ConnectAsync(clientOptions, stoppingToken);
                    await client.SubscribeAsync(factory.CreateSubscribeOptionsBuilder()
                        .WithTopicFilter(f => f.WithTopic("iot/+/+").WithAtLeastOnceQoS()).Build(), stoppingToken);
                    log.LogInformation("MQTT broker'a bağlanıldı: {Host}:{Port}", o.Host, o.Port);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("MQTT bağlantısı kurulamadı: {Message}", ex.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
        }
    }
}
