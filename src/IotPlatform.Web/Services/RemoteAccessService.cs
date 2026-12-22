using System.Security.Claims;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IotPlatform.Web.Services;

public sealed class RemoteAccessException(string message) : Exception(message);

/// <summary>
/// "Bağlan" akışı: yetki ve onay anahtarı kontrolü → NetBird'de sadece o kullanıcıya, sadece o makinenin
/// portlarına süreli politika → oturum ve denetim kaydı. Süre dolunca politika silinir.
/// </summary>
public sealed class RemoteAccessService(
    ApplicationDbContext db,
    AccessScope scope,
    NetBirdClient netBird,
    AuditService audit,
    IOptions<PlatformOptions> platform,
    TimeProvider clock,
    ILogger<RemoteAccessService> log)
{
    private readonly PlatformOptions _p = platform.Value;

    public async Task<RemoteSession> OpenAsync(ClaimsPrincipal user, Guid machineId, int? minutes = null, CancellationToken ct = default)
    {
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier) ?? throw new RemoteAccessException("Oturum yok.");
        if (!CanUseRemoteAccess(user)) throw new RemoteAccessException("Uzak erişim yetkiniz yok.");

        var machine = await db.Machines.Include(m => m.Device).ThenInclude(d => d.Site)
                          .FirstOrDefaultAsync(m => m.Id == machineId, ct)
                      ?? throw new RemoteAccessException("Makine bulunamadı.");
        if (!await scope.CanSeeDeviceAsync(user, machine.DeviceId, ct))
            throw new RemoteAccessException("Bu makineye erişim yetkiniz yok.");

        // Blazor devresinde DbContext uzun ömürlü: sayfa açıldıktan sonra değişen port/cihaz bilgisi
        // izlenen eski nesnede kalmasın diye veritabanından tazele.
        await db.Entry(machine).ReloadAsync(ct);
        await db.Entry(machine.Device).ReloadAsync(ct);

        var device = machine.Device;
        var now = clock.GetUtcNow();
        if (!device.IsOnline(now)) throw new RemoteAccessException("Cihaz çevrimdışı.");
        if (_p.RequireApprovalSwitch && !device.ApprovalSwitchOn)
            throw new RemoteAccessException("Makinedeki uzak erişim onay anahtarı kapalı. Müşteriden açmasını isteyin.");

        var duration = TimeSpan.FromMinutes(Math.Clamp(minutes ?? _p.DefaultSessionMinutes, 5, 8 * 60));
        var session = new RemoteSession
        {
            UserId = userId,
            UserName = user.Identity?.Name ?? userId,
            MachineId = machine.Id,
            StartedAt = now,
            ExpiresAt = now + duration,
            Status = RemoteSessionStatus.Active
        };

        if (netBird.Enabled)
        {
            var appUser = await db.Users.FirstAsync(u => u.Id == userId, ct);
            if (string.IsNullOrEmpty(appUser.NetBirdGroupId))
                throw new RemoteAccessException("Kullanıcınızın NetBird grubu tanımlı değil (Kullanıcılar sayfası).");
            await EnsureDeviceGroupAsync(device, ct);

            var ports = machine.RemoteAccessPorts.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            // Cihazın kendisine SSH yalnızca Süper Admin'e; diğer roller sadece makine ağını görür.
            string[] devicePorts = user.IsInRole(Roles.SuperAdmin) ? ["22"] : [];
            session.NetBirdPolicyId = await netBird.CreateAccessPolicyAsync(
                $"oturum-{session.Id:N}", appUser.NetBirdGroupId, device.NetBirdGroupId!, ports, device.NetBirdResourceId,
                devicePorts, ct);
        }
        else
        {
            session.Note = "NetBird entegrasyonu kapalı (simülasyon).";
            log.LogWarning("NetBird kapalı: oturum {Session} sadece kayıt altına alındı.", session.Id);
        }

        db.RemoteSessions.Add(session);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, "Uzak erişim açıldı", nameof(Machine), machine.Id.ToString(),
            $"{device.Name} / {machine.Name} ({machine.Address}), süre {duration.TotalMinutes:0} dk",
            device.Site?.CustomerId, ct);
        return session;
    }

    public async Task CloseAsync(ClaimsPrincipal? user, Guid sessionId, RemoteSessionStatus status = RemoteSessionStatus.Closed,
        CancellationToken ct = default)
    {
        var session = await db.RemoteSessions.Include(s => s.Machine).ThenInclude(m => m.Device).ThenInclude(d => d.Site)
            .FirstAsync(s => s.Id == sessionId, ct);
        if (session.Status != RemoteSessionStatus.Active) return;

        if (user is not null)
        {
            var uid = user.FindFirstValue(ClaimTypes.NameIdentifier);
            if (uid != session.UserId && !user.IsInRole(Roles.SuperAdmin))
                throw new RemoteAccessException("Bu oturumu sadece açan kişi veya Süper Admin kapatabilir.");
        }

        if (netBird.Enabled && session.NetBirdPolicyId is { } policyId)
            await netBird.DeletePolicyAsync(policyId, ct);

        session.Status = status;
        session.EndedAt = clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, status == RemoteSessionStatus.Expired ? "Uzak erişim süresi doldu" : "Uzak erişim kapatıldı",
            nameof(Machine), session.MachineId.ToString(), session.Machine.Name, session.Machine.Device.Site?.CustomerId, ct);
    }

    public async Task<int> ExpireDueSessionsAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var due = await db.RemoteSessions
            .Where(s => s.Status == RemoteSessionStatus.Active && s.ExpiresAt <= now)
            .Select(s => s.Id).ToListAsync(ct);
        foreach (var id in due)
        {
            try { await CloseAsync(null, id, RemoteSessionStatus.Expired, ct); }
            catch (Exception ex) { log.LogError(ex, "Oturum kapatılamadı: {Session}", id); }
        }
        return due.Count;
    }

    public static bool CanUseRemoteAccess(ClaimsPrincipal user) =>
        user.IsInRole(Roles.SuperAdmin) || user.IsInRole(Roles.Technician) || user.IsInRole(Roles.CustomerAdmin);

    /// <summary>Cihazın NetBird eşini adından bulur ve ona özel bir grup açar (ilk bağlantıda bir kez).</summary>
    private async Task EnsureDeviceGroupAsync(Device device, CancellationToken ct)
    {
        if (!string.IsNullOrEmpty(device.NetBirdGroupId)) return;
        if (string.IsNullOrEmpty(device.NetBirdPeerId))
        {
            var peers = await netBird.ListPeersAsync(ct);
            var peer = peers.FirstOrDefault(p => string.Equals(p.Name, device.NetBirdHostname, StringComparison.OrdinalIgnoreCase)
                                                 || string.Equals(p.Hostname, device.NetBirdHostname, StringComparison.OrdinalIgnoreCase))
                       ?? throw new RemoteAccessException("Cihaz NetBird'de bulunamadı. Tünel kurulmuş mu?");
            device.NetBirdPeerId = peer.Id;
        }
        var group = await netBird.CreateGroupAsync($"cihaz-{device.Id:N}", [device.NetBirdPeerId!], ct);
        device.NetBirdGroupId = group.Id;
        await db.SaveChangesAsync(ct);
    }
}

/// <summary>Süresi dolan oturumları her dakika kapatır.</summary>
public sealed class RemoteSessionExpiryService(IServiceScopeFactory scopes, ILogger<RemoteSessionExpiryService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                using var scope = scopes.CreateScope();
                var n = await scope.ServiceProvider.GetRequiredService<RemoteAccessService>().ExpireDueSessionsAsync(stoppingToken);
                if (n > 0) log.LogInformation("{Count} uzak erişim oturumunun süresi doldu.", n);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError(ex, "Oturum süresi kontrolü başarısız.");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
