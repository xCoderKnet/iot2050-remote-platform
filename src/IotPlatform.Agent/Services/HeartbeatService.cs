using IotPlatform.Agent.Plc;
using IotPlatform.Contracts;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>Periyodik "çevrimiçiyim" bildirimi. Platformdaki ayar sürümü değişmişse yeni ayarı çeker.</summary>
public sealed class HeartbeatService(
    IOptions<AgentOptions> options,
    IdentityStore identity,
    PlatformClient platform,
    ConfigStore config,
    PollingService polling,
    ApprovalSwitchService approval,
    Outbox outbox,
    SystemInfo system,
    ILogger<HeartbeatService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await identity.GetAsync(stoppingToken);
        var first = true;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, options.Value.HeartbeatSeconds)));
        do
        {
            try
            {
                var hb = new HeartbeatRequest(
                    SystemInfo.AgentVersion,
                    NetBirdControl.IsTunnelUp(),
                    approval.IsOn,
                    system.CpuTemperatureC(),
                    system.DiskUsedPercent(),
                    system.UptimeSeconds(),
                    outbox.Count(),
                    [.. polling.Status.Select(s => s with
                    {
                        OrdersEnabled = config.Current.Machines.FirstOrDefault(m => m.MachineId == s.MachineId) is { } m
                                        && WorkOrderTargetFactory.CanWrite(m, options.Value)
                    })]);
                var res = await platform.HeartbeatAsync(hb, stoppingToken);
                if (res is not null && (first || res.ConfigVersion != config.Current.Version))
                    await config.RefreshAsync(stoppingToken);
                first = false;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogWarning("Kalp atışı gönderilemedi: {Message}", ex.Message);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
