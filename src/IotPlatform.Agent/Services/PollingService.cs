using System.Collections.Concurrent;
using System.Text.Json;
using IotPlatform.Agent.Plc;
using IotPlatform.Contracts;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>Her makine için ayrı okuma döngüsü. Ayar değişince döngüler yeniden başlar.</summary>
public sealed class PollingService(ConfigStore config, Outbox outbox, IdentityStore identity,
    IOptions<AgentOptions> options, ILoggerFactory loggers, ILogger<PollingService> log)
    : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, MachineConnectionStatus> _status = new();
    private CancellationTokenSource? _loops;
    private readonly List<Task> _tasks = [];
    private readonly SemaphoreSlim _restart = new(1, 1);

    public IReadOnlyList<MachineConnectionStatus> Status => [.. _status.Values];

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var id = await identity.GetAsync(stoppingToken);
        config.Changed += cfg => _ = RestartAsync(id.DeviceId, cfg, stoppingToken);
        config.LoadCached();
        await RestartAsync(id.DeviceId, config.Current, stoppingToken);
        await Task.Delay(Timeout.Infinite, stoppingToken).ContinueWith(_ => { });
        await StopLoopsAsync();
    }

    private async Task RestartAsync(Guid deviceId, AgentConfig cfg, CancellationToken stoppingToken)
    {
        await _restart.WaitAsync(stoppingToken);
        try
        {
            await StopLoopsAsync();
            _status.Clear();
            _loops = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            foreach (var m in cfg.Machines.Where(m => m.Tags.Count > 0))
                _tasks.Add(Task.Run(() => PollMachineAsync(deviceId, m, _loops.Token), _loops.Token));
            log.LogInformation("{Count} makine için veri toplama başladı.", _tasks.Count);
        }
        finally { _restart.Release(); }
    }

    private async Task StopLoopsAsync()
    {
        if (_loops is null) return;
        await _loops.CancelAsync();
        try { await Task.WhenAll(_tasks); } catch { /* iptal */ }
        _tasks.Clear();
        _loops.Dispose();
        _loops = null;
    }

    private async Task PollMachineAsync(Guid deviceId, MachineConfig m, CancellationToken ct)
    {
        var topic = AgentApi.TelemetryTopic(deviceId, m.MachineId);
        var interval = TimeSpan.FromMilliseconds(Math.Max(100, m.PollIntervalMs));
        IPlcReader? reader = null;
        var backoff = TimeSpan.FromSeconds(2);

        while (!ct.IsCancellationRequested)
        {
            try
            {
                reader ??= PlcReaderFactory.Create(m, options.Value, loggers);
                if (!reader.IsConnected)
                {
                    await reader.ConnectAsync(ct);
                    log.LogInformation("{Machine} ({Address}) bağlandı.", m.Name, m.Address);
                    backoff = TimeSpan.FromSeconds(2);
                }
                var values = await reader.ReadAsync(m.Tags, ct);
                outbox.Enqueue(topic, JsonSerializer.Serialize(new TelemetryMessage(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), values)));
                _status[m.MachineId] = new MachineConnectionStatus(m.MachineId, true, null);
                await Task.Delay(interval, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                _status[m.MachineId] = new MachineConnectionStatus(m.MachineId, false, ex.Message);
                log.LogWarning("{Machine} okunamadı: {Message}. {Delay} sn sonra tekrar.", m.Name, ex.Message, backoff.TotalSeconds);
                if (reader is not null) { await reader.DisposeAsync(); reader = null; }
                try { await Task.Delay(backoff, ct); } catch (OperationCanceledException) { break; }
                backoff = TimeSpan.FromSeconds(Math.Min(60, backoff.TotalSeconds * 2));
            }
        }
        if (reader is not null) await reader.DisposeAsync();
    }
}
