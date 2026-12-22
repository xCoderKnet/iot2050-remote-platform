using System.Collections.Concurrent;
using System.Security.Cryptography;
using IotPlatform.Agent.Plc;
using IotPlatform.Contracts;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>
/// İş emirlerini sunucudan çeker, dosyayı doğrular, makineye yazar ve cevabı bildirir.
/// Kural: "Cihazda" bildirimi sunucuya ulaşmadan makineye yazılmaz; yazılmış emir bir daha yazılmaz.
/// </summary>
public sealed class WorkOrderAgentService(IOptions<AgentOptions> options, IdentityStore identity, PlatformClient platform,
    ConfigStore config, ILogger<WorkOrderAgentService> log) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, byte> _active = new();
    private string Root => Path.Combine(options.Value.DataDirectory, "orders");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await identity.GetAsync(stoppingToken);
        var wait = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                foreach (var order in await platform.GetOrdersAsync(wait, stoppingToken))
                    if (_active.TryAdd(order.Id, 0)) _ = HandleSafelyAsync(order, stoppingToken);
                wait = 15;
                await Task.Delay(500, stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("İş emirleri alınamadı: {Message}", ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
        }
    }

    private async Task HandleSafelyAsync(WorkOrderDto order, CancellationToken ct)
    {
        try { await HandleAsync(order, ct); }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogError(ex, "İş emri {No} işlenemedi.", order.OrderNo); }
        catch (OperationCanceledException) { }
        finally { _active.TryRemove(order.Id, out _); }
    }

    private async Task HandleAsync(WorkOrderDto order, CancellationToken ct)
    {
        var machine = config.Current.Machines.FirstOrDefault(m => m.MachineId == order.MachineId);
        var target = machine is null ? null : WorkOrderTargetFactory.Create(machine);
        if (target is null)
        {
            await ReportAsync(order, WorkOrderStatus.Failed,
                machine is null ? "Makine cihazın ayarında yok ya da veri toplama kapalı." : "Bu makineye iş emri yazma henüz açık değil.", ct);
            return;
        }

        if (order.Status == WorkOrderStatus.OnDevice)
        {
            // Agent tam yazma sırasında kapanmış: yazıldı mı bilinmiyor, ikinci kez yazma.
            if ((await target.ReadReplyAsync(order.Sequence, ct)).Kind == MachineReplyKind.None)
            {
                await ReportAsync(order, WorkOrderStatus.Failed, "Cihaz yeniden başladı, emrin yazılıp yazılmadığı belirsiz. Makineden kontrol edin.", ct);
                return;
            }
            if (!await ReportAsync(order, WorkOrderStatus.Written, null, ct)) return;
        }
        else if (order.Status == WorkOrderStatus.Pending)
        {
            string? file;
            try { file = await DownloadAsync(order, ct); }
            catch (InvalidDataException ex) { await ReportAsync(order, WorkOrderStatus.Failed, ex.Message, ct); return; }

            // Tek deneme: bildirim ulaşmazsa makineye yazılmaz, emir sunucuda Bekliyor kalır ve yeniden alınır.
            if (!await platform.ReportOrderAsync(order.Id, new(WorkOrderStatus.OnDevice, null, null, null), ct)) return;
            try { await target.WriteAsync(order, file, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                await ReportAsync(order, WorkOrderStatus.Failed, $"Makineye yazılamadı: {ex.Message}", ct);
                return;
            }
            log.LogInformation("İş emri {No} makineye yazıldı ({Machine}).", order.OrderNo, machine!.Name);
            if (!await ReportAsync(order, WorkOrderStatus.Written, null, ct)) return;
        }

        await TrackAsync(order, target, ct);
    }

    private async Task TrackAsync(WorkOrderDto order, IWorkOrderTarget target, CancellationToken ct)
    {
        var accepted = order.Status == WorkOrderStatus.Accepted;
        var lastProduced = -1;
        var giveUp = DateTime.UtcNow.AddMinutes(10); // cevap hiç gelmezse; sunucu zaten zaman aşımı gösterir
        while (true)
        {
            MachineReply reply;
            try { reply = await target.ReadReplyAsync(order.Sequence, ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("İş emri {No} cevabı okunamadı: {Message}", order.OrderNo, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
                continue;
            }
            switch (reply.Kind)
            {
                case MachineReplyKind.Rejected:
                    await ReportAsync(order, WorkOrderStatus.Rejected, reply.Message, ct, reply.Code);
                    return;
                case MachineReplyKind.Completed:
                    await ReportAsync(order, WorkOrderStatus.Completed, null, ct, reply.Code, reply.Produced);
                    return;
                case MachineReplyKind.Accepted when !accepted || reply.Produced != lastProduced:
                    if (!await ReportAsync(order, WorkOrderStatus.Accepted, null, ct, reply.Code, reply.Produced)) return;
                    accepted = true;
                    lastProduced = reply.Produced;
                    break;
                case MachineReplyKind.None when accepted:
                    await ReportAsync(order, WorkOrderStatus.Failed, "Makine bu emri artık göstermiyor (başka emir ya da yeniden başlatma).", ct);
                    return;
                case MachineReplyKind.None when DateTime.UtcNow > giveUp:
                    return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    private async Task<string?> DownloadAsync(WorkOrderDto order, CancellationToken ct)
    {
        if (order.FileName is null) return null;
        var bytes = await platform.GetOrderFileAsync(order.Id, ct);
        if (bytes.Length != order.FileSize || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(order.FileSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Dosya bozuk geldi (SHA-256 tutmuyor). Makineye yazılmadı.");
        DeleteOldFiles();
        var dir = Directory.CreateDirectory(Path.Combine(Root, order.Id.ToString("N"))).FullName;
        var path = Path.Combine(dir, Path.GetFileName(order.FileName));
        await File.WriteAllBytesAsync(path, bytes, ct);
        return path;
    }

    private void DeleteOldFiles()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var d in new DirectoryInfo(Root).GetDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)))
            try { d.Delete(true); } catch (IOException ex) { log.LogWarning("Eski iş emri dosyası silinemedi: {Message}", ex.Message); }
    }

    /// <summary>İnternet kesikse gelene kadar dener. false: sunucu emri kapatmış.</summary>
    private async Task<bool> ReportAsync(WorkOrderDto order, WorkOrderStatus status, string? message, CancellationToken ct, int? code = null, int? produced = null)
    {
        while (true)
        {
            try { return await platform.ReportOrderAsync(order.Id, new(status, code, message, produced), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("İş emri {No} durumu bildirilemedi: {Message}", order.OrderNo, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
