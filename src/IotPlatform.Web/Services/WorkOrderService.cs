using System.Collections.Concurrent;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using IotPlatform.Contracts;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace IotPlatform.Web.Services;

public sealed class WorkOrderException(string message) : Exception(message);

public sealed record NewWorkOrder(string OrderNo, WorkMaterial Material, double PartLengthMm, int Quantity, string? FileName, byte[]? File);

/// <summary>Bekleyen cihaz isteğini yeni emir gelince uyandırır.</summary>
public sealed class WorkOrderNotifier
{
    private readonly ConcurrentDictionary<Guid, TaskCompletionSource> _waiters = new();
    public Task WaitAsync(Guid deviceId) =>
        _waiters.GetOrAdd(deviceId, _ => new(TaskCreationOptions.RunContinuationsAsynchronously)).Task;
    public void Publish(Guid deviceId) { if (_waiters.TryRemove(deviceId, out var w)) w.TrySetResult(); }
}

/// <summary>Panel → cihaz → makine iş emri. Cihaz emri kendisi çeker, durumu geri bildirir.</summary>
public sealed partial class WorkOrderService(ApplicationDbContext db, AccessScope scope, AuditService audit, WorkOrderNotifier notifier, TimeProvider clock)
{
    public const int MaxFileBytes = 16 * 1024 * 1024;
    public static readonly string[] AllowedExtensions = [".dxf", ".nc", ".mpf", ".spf", ".cnc", ".gcode", ".lst", ".json", ".csv", ".txt"];
    /// <summary>Makineye yazıldıktan sonra cevap için beklenen süre.</summary>
    public static readonly TimeSpan ResponseTimeout = TimeSpan.FromMinutes(2);
    /// <summary>Cihaz çevrimdışıysa emrin sunucuda bekleyeceği süre.</summary>
    public static readonly TimeSpan PendingTimeout = TimeSpan.FromHours(24);

    public static bool CanSend(ClaimsPrincipal user) =>
        user.IsInRole(Roles.SuperAdmin) || user.IsInRole(Roles.Technician) || user.IsInRole(Roles.CustomerAdmin);

    public async Task<WorkOrder> CreateAsync(ClaimsPrincipal user, Guid machineId, NewWorkOrder req, CancellationToken ct = default)
    {
        if (!CanSend(user)) throw new WorkOrderException("İş emri gönderme yetkiniz yok.");
        var machine = await db.Machines.AsNoTracking().Include(m => m.Device).ThenInclude(d => d.Site)
            .FirstOrDefaultAsync(m => m.Id == machineId, ct);
        if (machine is null || !await scope.CanSeeDeviceAsync(user, machine.DeviceId, ct))
            throw new WorkOrderException("Makine bulunamadı veya yetkiniz yok.");
        Validate(req);
        if (!machine.OrdersEnabled) throw new WorkOrderException("Bu makineye iş emri yazma cihazda açık değil.");
        if (machine.Protocol == PlcProtocol.S7)
        {
            // PLC emri numarasıyla izler: DInt olmalı ve süren/bitmiş başka emirle karışmamalı.
            var no = req.OrderNo.Trim();
            if (!int.TryParse(no, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) || n == 0 || no[0] == '0')
                throw new WorkOrderException("Bu makinede emir no sadece rakam olmalı (1 - 2147483647).");
            if (await db.WorkOrders.AnyAsync(o => o.MachineId == machineId && o.OrderNo == no && o.Status != WorkOrderStatus.Rejected
                                                  && o.Status != WorkOrderStatus.Failed && o.Status != WorkOrderStatus.Cancelled
                                                  && o.Status != WorkOrderStatus.TimedOut, ct))
                throw new WorkOrderException($"{no} numaralı emir bu makineye zaten gönderilmiş.");
        }

        var now = clock.GetUtcNow();
        var order = new WorkOrder
        {
            MachineId = machineId,
            Sequence = (await db.WorkOrders.Where(o => o.MachineId == machineId).MaxAsync(o => (int?)o.Sequence, ct) ?? 0) + 1,
            OrderNo = req.OrderNo.Trim(),
            Material = req.Material,
            PartLengthMm = req.PartLengthMm,
            Quantity = req.Quantity,
            UserId = user.FindFirstValue(ClaimTypes.NameIdentifier),
            UserName = user.Identity?.Name ?? "",
            CreatedAt = now,
            UpdatedAt = now
        };
        db.WorkOrders.Add(order);
        if (req.File is { } file)
        {
            order.FileName = req.FileName!.Trim();
            order.FileSize = file.Length;
            order.FileSha256 = Convert.ToHexString(SHA256.HashData(file));
            db.WorkOrderFiles.Add(new WorkOrderFile { WorkOrderId = order.Id, Content = file });
        }
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateException)
        {
            db.ChangeTracker.Clear();
            throw new WorkOrderException("Aynı anda başka bir emir gönderildi. Tekrar deneyin.");
        }
        await audit.WriteAsync(user, "İş emri gönderildi", nameof(Machine), machineId.ToString(),
            $"{machine.Name}: {order.OrderNo}, {order.Quantity} adet{(order.FileName is null ? "" : $", {order.FileName}")}",
            machine.Device.Site?.CustomerId, ct);
        notifier.Publish(machine.DeviceId);
        return order;
    }

    public static void Validate(NewWorkOrder r)
    {
        // S7 String alanına sığmalı ve makine ekranında bozulmamalı: sadece ASCII.
        if (!OrderNoRegex().IsMatch(r.OrderNo.Trim())) throw new WorkOrderException("Emir no 1-20 karakter olmalı; harf, rakam, nokta, tire, alt çizgi (Türkçe karakter yok).");
        if (!Enum.IsDefined(r.Material)) throw new WorkOrderException("Malzeme tipi geçersiz.");
        if (r.Quantity is < 1 or > 100_000) throw new WorkOrderException("Adet 1 ile 100.000 arasında olmalı.");
        if (!(r.PartLengthMm is > 0 and <= 20_000)) throw new WorkOrderException("Parça boyu 0'dan büyük, en fazla 20.000 mm olmalı.");
        if (r.File is null) return;
        if (r.File.Length is 0 or > MaxFileBytes) throw new WorkOrderException("Dosya boş ya da 16 MB'tan büyük.");
        var name = r.FileName?.Trim() ?? "";
        if (!FileNameRegex().IsMatch(name)) throw new WorkOrderException("Dosya adı en fazla 60 karakter olmalı; harf, rakam, boşluk, nokta, tire, alt çizgi (Türkçe karakter yok).");
        if (!AllowedExtensions.Contains(Path.GetExtension(name).ToLowerInvariant()))
            throw new WorkOrderException($"Bu dosya türü gönderilemez. İzin verilenler: {string.Join(", ", AllowedExtensions)}");
    }

    [GeneratedRegex(@"\A[A-Za-z0-9._-]{1,20}\z")] private static partial Regex OrderNoRegex();
    [GeneratedRegex(@"\A[A-Za-z0-9_-][A-Za-z0-9 ._-]{0,59}\z")] private static partial Regex FileNameRegex();

    /// <summary>Bekleyen emir hemen iptal olur. Makinenin kabul ettiği emir için cihaz makineden iptal ister; çalışan emri makine bırakmaz.</summary>
    public async Task CancelAsync(ClaimsPrincipal user, Guid orderId, CancellationToken ct = default)
    {
        if (!CanSend(user)) throw new WorkOrderException("Yetkiniz yok.");
        var o = await db.WorkOrders.AsNoTracking().Include(x => x.Machine).ThenInclude(m => m.Device).ThenInclude(d => d.Site)
            .FirstOrDefaultAsync(x => x.Id == orderId, ct);
        if (o is null || !await scope.CanSeeDeviceAsync(user, o.Machine.DeviceId, ct)) throw new WorkOrderException("Emir bulunamadı.");
        var now = clock.GetUtcNow();
        var changed = await db.WorkOrders.Where(x => x.Id == orderId && x.Status == WorkOrderStatus.Pending)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, WorkOrderStatus.Cancelled).SetProperty(x => x.UpdatedAt, now), ct);
        if (changed == 0)
        {
            changed = await db.WorkOrders.Where(x => x.Id == orderId && x.Status == WorkOrderStatus.Accepted)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CancelRequested, true), ct);
            if (changed == 0) throw new WorkOrderException("Emir bu durumdayken iptal edilemez.");
            notifier.Publish(o.Machine.DeviceId);
        }
        await audit.WriteAsync(user, "İş emri iptali istendi", nameof(Machine), o.MachineId.ToString(), o.OrderNo, o.Machine.Device.Site?.CustomerId, ct);
    }

    /// <summary>Cihazın bitmemiş emirleri. Bekleyen emir yoksa wait kadar yeni emir beklenir.</summary>
    public async Task<List<WorkOrderDto>> OpenForDeviceAsync(Guid deviceId, TimeSpan wait, CancellationToken ct = default)
    {
        var signal = notifier.WaitAsync(deviceId);
        var orders = await QueryAsync();
        if (wait <= TimeSpan.Zero || orders.Any(o => o.Status == WorkOrderStatus.Pending)) return orders;
        await Task.WhenAny(signal, Task.Delay(wait, ct));
        ct.ThrowIfCancellationRequested();
        return await QueryAsync();

        Task<List<WorkOrderDto>> QueryAsync() => db.WorkOrders.AsNoTracking()
            .Where(o => o.Machine.DeviceId == deviceId && o.Status <= WorkOrderStatus.Accepted)
            .OrderBy(o => o.Sequence)
            .Select(o => new WorkOrderDto(o.Id, o.MachineId, o.Sequence, o.OrderNo, o.Material, o.PartLengthMm, o.Quantity,
                o.FileName, o.FileSize, o.FileSha256, o.Status, o.CancelRequested))
            .ToListAsync(ct);
    }

    public Task<byte[]?> FileForDeviceAsync(Guid deviceId, Guid orderId, CancellationToken ct = default) =>
        db.WorkOrderFiles.Where(f => f.WorkOrderId == orderId && f.WorkOrder.Machine.DeviceId == deviceId)
            .Select(f => f.Content).FirstOrDefaultAsync(ct)!;

    /// <summary>null: emir bu cihazın değil. false: geçiş geçersiz.</summary>
    public async Task<bool?> ReportAsync(Guid deviceId, Guid orderId, WorkOrderStatusUpdate u, CancellationToken ct = default)
    {
        var o = await db.WorkOrders.AsNoTracking().Include(x => x.Machine).ThenInclude(m => m.Device).ThenInclude(d => d.Site)
            .FirstOrDefaultAsync(x => x.Id == orderId && x.Machine.DeviceId == deviceId, ct);
        if (o is null) return null;
        if (!CanMove(o.Status, u.Status)) return false;

        var now = clock.GetUtcNow();
        var message = u.Message is { Length: > 500 } m ? m[..500] : u.Message;
        // Koşullu güncelleme: panelden iptal ile cihazın emri alması yarışırsa yalnızca biri kazanır.
        var changed = await db.WorkOrders.Where(x => x.Id == orderId && x.Status == o.Status)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, u.Status)
                .SetProperty(x => x.ResultCode, u.ResultCode)
                .SetProperty(x => x.Message, message)
                .SetProperty(x => x.CancelRequested, x => x.CancelRequested && !u.CancelHandled)
                .SetProperty(x => x.Produced, x => u.Produced ?? x.Produced)
                .SetProperty(x => x.UpdatedAt, now), ct);
        if (changed == 0) return false;
        if (u.Status != o.Status && u.Status >= WorkOrderStatus.Accepted)
            await audit.WriteAsync(null, $"İş emri: {DisplayName(u.Status)}", nameof(Machine), o.MachineId.ToString(),
                $"{o.Machine.Name}: {o.OrderNo}{(message is null ? "" : $" ({message})")}", o.Machine.Device.Site?.CustomerId, ct);
        return true;
    }

    /// <summary>Cihazın bildirebileceği geçişler. Aynı durum, adet ilerlemesi için yalnızca Accepted'da tekrarlanabilir.</summary>
    public static bool CanMove(WorkOrderStatus from, WorkOrderStatus to) => from switch
    {
        WorkOrderStatus.Pending => to is WorkOrderStatus.OnDevice or WorkOrderStatus.Failed,
        WorkOrderStatus.OnDevice => to is WorkOrderStatus.Written or WorkOrderStatus.Failed,
        WorkOrderStatus.Written or WorkOrderStatus.TimedOut =>
            to is WorkOrderStatus.Accepted or WorkOrderStatus.Rejected or WorkOrderStatus.Completed or WorkOrderStatus.Failed,
        WorkOrderStatus.Accepted => to is WorkOrderStatus.Accepted or WorkOrderStatus.Completed or WorkOrderStatus.Failed or WorkOrderStatus.Cancelled,
        _ => false
    };

    public async Task<int> ExpireAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var pendingLimit = now - PendingTimeout;
        var responseLimit = now - ResponseTimeout;
        return await db.WorkOrders
                   .Where(o => o.Status == WorkOrderStatus.Pending && o.UpdatedAt < pendingLimit)
                   .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, WorkOrderStatus.Cancelled)
                       .SetProperty(o => o.Message, "Cihaz 24 saat içinde emri almadı.").SetProperty(o => o.UpdatedAt, now), ct)
               + await db.WorkOrders
                   .Where(o => (o.Status == WorkOrderStatus.OnDevice || o.Status == WorkOrderStatus.Written) && o.UpdatedAt < responseLimit)
                   .ExecuteUpdateAsync(s => s.SetProperty(o => o.Status, WorkOrderStatus.TimedOut)
                       .SetProperty(o => o.Message, "Makineden cevap gelmedi. Makineden kontrol edin; emir kendiliğinden yeniden gönderilmez.")
                       .SetProperty(o => o.UpdatedAt, now), ct);
    }

    public static string DisplayName(WorkMaterial m) => m == WorkMaterial.Siradaki ? "Sıradaki" : m.ToString();

    public static string DisplayName(WorkOrderStatus s) => s switch
    {
        WorkOrderStatus.Pending => "Bekliyor",
        WorkOrderStatus.OnDevice => "Cihazda",
        WorkOrderStatus.Written => "Makineye yazıldı",
        WorkOrderStatus.Accepted => "Kabul edildi",
        WorkOrderStatus.Completed => "Tamamlandı",
        WorkOrderStatus.Rejected => "Reddedildi",
        WorkOrderStatus.Failed => "Hata",
        WorkOrderStatus.TimedOut => "Zaman aşımı",
        WorkOrderStatus.Cancelled => "İptal",
        _ => s.ToString()
    };
}

/// <summary>Cevapsız kalan emirleri kapatır.</summary>
public sealed class WorkOrderTimeoutService(IServiceScopeFactory scopes, ILogger<WorkOrderTimeoutService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                using var scope = scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<WorkOrderService>().ExpireAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { log.LogError(ex, "İş emri zaman aşımı kontrolü başarısız."); }
        }
    }
}
