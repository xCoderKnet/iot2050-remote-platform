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
    ConfigStore config, ILogger<WorkOrderAgentService> log, Func<MachineConfig, IWorkOrderTarget?>? createTarget = null) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, byte> _active = new();
    private readonly ConcurrentDictionary<Guid, byte> _cancelRequests = new();
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _machineGates = new();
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
                {
                    if (order.CancelRequested) _cancelRequests.TryAdd(order.Id, 0);
                    if (_active.TryAdd(order.Id, 0)) _ = HandleSafelyAsync(order, stoppingToken);
                }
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
        finally { _cancelRequests.TryRemove(order.Id, out _); _active.TryRemove(order.Id, out _); }
    }

    private async Task HandleAsync(WorkOrderDto order, CancellationToken ct)
    {
        var machine = config.Current.Machines.FirstOrDefault(m => m.MachineId == order.MachineId);
        await using var target = machine is null ? null : createTarget?.Invoke(machine) ?? WorkOrderTargetFactory.Create(machine, options.Value);
        if (target is null)
        {
            await ReportAsync(order, WorkOrderStatus.Failed,
                machine is null ? "Makine cihazın ayarında yok ya da veri toplama kapalı." : "Bu makineye iş emri yazma cihazda açık değil.", ct);
            return;
        }

        int sequence;
        if (order.Status == WorkOrderStatus.Pending)
        {
            try { await DownloadAsync(order, ct); }
            catch (InvalidDataException ex) { await ReportAsync(order, WorkOrderStatus.Failed, ex.Message, ct); return; }

            // Makinede tek emir alanı var: önceki emir cevaplanmadan yenisi yazılmaz.
            var gate = _machineGates.GetOrAdd(order.MachineId, _ => new(1, 1));
            await gate.WaitAsync(ct);
            try
            {
                // Tek deneme: bildirim ulaşmazsa makineye yazılmaz, emir sunucuda Bekliyor kalır ve yeniden alınır.
                if (!await platform.ReportOrderAsync(order.Id, new(WorkOrderStatus.OnDevice, null, null, null), ct)) return;
                try
                {
                    sequence = await target.GetNextSequenceAsync(ct);
                    await SaveSequenceAsync(order, sequence, ct); // yazmadan önce: agent kapanırsa cevap yine bulunur
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    await ReportAsync(order, WorkOrderStatus.Failed, $"Makineye yazılmadı: {ex.Message}", ct);
                    return;
                }
                string? unsure = null;
                try { await target.WriteAsync(order, sequence, ct); }
                catch (Exception ex) when (!ct.IsCancellationRequested) { unsure = $"Yazma yarıda kesildi ({ex.Message}). Makinenin cevabı bekleniyor."; }
                log.LogInformation("İş emri {No} makineye yazıldı ({Machine}, sıra {Sequence}).", order.OrderNo, machine!.Name, sequence);
                if (!await ReportAsync(order, WorkOrderStatus.Written, unsure, ct)) return;
                await WaitForAnswerAsync(order, target, sequence, ct);
            }
            finally { gate.Release(); }
        }
        else if (await LoadSequenceAsync(order, ct) is { } saved)
        {
            sequence = saved;
            if (order.Status == WorkOrderStatus.OnDevice && !await ReportAsync(order, WorkOrderStatus.Written, "Cihaz yeniden başladı, makinenin cevabı bekleniyor.", ct)) return;
        }
        else
        {
            await ReportAsync(order, WorkOrderStatus.Failed, order.Status == WorkOrderStatus.OnDevice
                ? "Cihaz yeniden başladı, emir makineye yazılmadı." : "Cihazdaki emir kaydı kayıp. Makineden kontrol edin.", ct);
            return;
        }

        await TrackAsync(order, target, sequence, ct);
    }

    /// <summary>PLC cevap verene kadar (en fazla 30 sn) emir alanını başka emre kapalı tutar.</summary>
    private static async Task WaitForAnswerAsync(WorkOrderDto order, IWorkOrderTarget target, int sequence, CancellationToken ct)
    {
        for (var end = DateTime.UtcNow.AddSeconds(30); DateTime.UtcNow < end; await Task.Delay(200, ct))
            try { if ((await target.ReadReplyAsync(order, sequence, ct)).Kind != MachineReplyKind.None) return; }
            catch (Exception) when (!ct.IsCancellationRequested) { /* TrackAsync yeniden dener ve günlüğe yazar */ }
    }

    private string SequencePath(WorkOrderDto order) => Path.Combine(Root, order.Id.ToString("N"), "sira.txt");

    private async Task SaveSequenceAsync(WorkOrderDto order, int sequence, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SequencePath(order))!);
        await File.WriteAllTextAsync(SequencePath(order), sequence.ToString(), ct);
    }

    private async Task<int?> LoadSequenceAsync(WorkOrderDto order, CancellationToken ct) =>
        File.Exists(SequencePath(order)) && int.TryParse(await File.ReadAllTextAsync(SequencePath(order), ct), out var n) ? n : null;

    private async Task TrackAsync(WorkOrderDto order, IWorkOrderTarget target, int sequence, CancellationToken ct)
    {
        var accepted = order.Status == WorkOrderStatus.Accepted;
        (int, string?) last = (-1, null);
        var giveUp = DateTime.UtcNow.AddMinutes(10); // cevap hiç gelmezse; sunucu zaten zaman aşımı gösterir
        while (true)
        {
            MachineReply reply;
            try { reply = await target.ReadReplyAsync(order, sequence, ct); }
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
                case MachineReplyKind.Accepted when !accepted || (reply.Produced, reply.Message) != last:
                    if (!await ReportAsync(order, WorkOrderStatus.Accepted, reply.Message, ct, reply.Code, reply.Produced)) return;
                    accepted = true;
                    last = (reply.Produced, reply.Message);
                    break;
                case MachineReplyKind.None when accepted && _cancelRequests.ContainsKey(order.Id):
                    await ReportAsync(order, WorkOrderStatus.Cancelled, null, ct); // iptal, agent kapanmadan hemen önce işlenmiş
                    return;
                case MachineReplyKind.None when accepted:
                    await ReportAsync(order, WorkOrderStatus.Failed, "Makine bu emri bıraktı: yerine başka emir alınmış ya da PLC belleği sıfırlanmış.", ct);
                    return;
                case MachineReplyKind.None when DateTime.UtcNow > giveUp:
                    return;
            }
            if (accepted && _cancelRequests.ContainsKey(order.Id) && await CancelAsync(order, target, reply, ct)) return;
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    /// <summary>true: emir kapandı, izleme bitsin. Bağlantı hatasında istek durur ve sonraki turda yeniden denenir.</summary>
    private async Task<bool> CancelAsync(WorkOrderDto order, IWorkOrderTarget target, MachineReply current, CancellationToken ct)
    {
        var gate = _machineGates.GetOrAdd(order.MachineId, _ => new(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            var sequence = await target.GetNextSequenceAsync(ct);
            await target.WriteCancelAsync(order, sequence, ct);
            for (var end = DateTime.UtcNow.AddSeconds(10); DateTime.UtcNow < end; await Task.Delay(200, ct))
            {
                var reply = await target.ReadCancelReplyAsync(sequence, ct);
                if (reply.Kind == MachineReplyKind.None) continue;
                if (reply.Kind != MachineReplyKind.Rejected)
                {
                    await ReportAsync(order, WorkOrderStatus.Cancelled, null, ct);
                    return true;
                }
                _cancelRequests.TryRemove(order.Id, out _);
                return !await ReportAsync(order, WorkOrderStatus.Accepted, $"İptal edilemedi: {reply.Message}", ct, reply.Code, current.Produced, cancelHandled: true);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { log.LogWarning("İş emri {No} iptali yazılamadı: {Message}", order.OrderNo, ex.Message); }
        finally { gate.Release(); }
        return false;
    }

    private async Task DownloadAsync(WorkOrderDto order, CancellationToken ct)
    {
        if (order.FileName is null) return;
        var bytes = await platform.GetOrderFileAsync(order.Id, ct);
        if (bytes.Length != order.FileSize || !Convert.ToHexString(SHA256.HashData(bytes)).Equals(order.FileSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Dosya bozuk geldi (SHA-256 tutmuyor). Makineye yazılmadı.");
        DeleteOldFiles();
        var dir = Directory.CreateDirectory(Path.Combine(Root, order.Id.ToString("N"))).FullName;
        var path = Path.Combine(dir, Path.GetFileName(order.FileName));
        await File.WriteAllBytesAsync(path, bytes, ct);
    }

    private void DeleteOldFiles()
    {
        if (!Directory.Exists(Root)) return;
        foreach (var d in new DirectoryInfo(Root).GetDirectories().Where(d => d.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)))
            try { d.Delete(true); } catch (IOException ex) { log.LogWarning("Eski iş emri dosyası silinemedi: {Message}", ex.Message); }
    }

    /// <summary>İnternet kesikse gelene kadar dener. false: sunucu emri kapatmış.</summary>
    private async Task<bool> ReportAsync(WorkOrderDto order, WorkOrderStatus status, string? message, CancellationToken ct, int? code = null, int? produced = null, bool cancelHandled = false)
    {
        while (true)
        {
            try { return await platform.ReportOrderAsync(order.Id, new(status, code, message, produced, cancelHandled), ct); }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                log.LogWarning("İş emri {No} durumu bildirilemedi: {Message}", order.OrderNo, ex.Message);
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            }
        }
    }
}
