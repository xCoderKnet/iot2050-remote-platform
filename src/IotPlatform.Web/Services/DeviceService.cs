using System.Security.Claims;
using IotPlatform.Contracts;
using IotPlatform.Web.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IotPlatform.Web.Services;

public sealed record CreatedDevice(Guid DeviceId, string EnrollmentToken, DateTimeOffset ExpiresAt);

public sealed class EnrollmentException(string message) : Exception(message);

/// <summary>Cihaz yaşam döngüsü: oluşturma (stok), kayıt, kalp atışı, ayar, hizmet dışı.</summary>
public sealed class DeviceService(
    ApplicationDbContext db,
    NetBirdClient netBird,
    AuditService audit,
    IOptions<PlatformOptions> platform,
    IOptions<NetBirdOptions> netBirdOptions,
    TimeProvider clock,
    ILogger<DeviceService> log)
{
    private readonly PlatformOptions _p = platform.Value;

    /// <summary>Atölyede yeni cihaz: panelde "stokta" olarak açılır, tek seferlik kayıt anahtarı döner.</summary>
    public async Task<CreatedDevice> CreateAsync(ClaimsPrincipal user, string name, CancellationToken ct = default)
    {
        var token = Secrets.NewToken();
        var device = new Device
        {
            Name = name.Trim(),
            EnrollmentTokenHash = Secrets.Hash(token),
            EnrollmentTokenExpiresAt = clock.GetUtcNow().AddDays(_p.EnrollmentTokenDays)
        };
        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, "Cihaz oluşturuldu", nameof(Device), device.Id.ToString(), device.Name, ct: ct);
        return new CreatedDevice(device.Id, token, device.EnrollmentTokenExpiresAt!.Value);
    }

    /// <summary>Kayıt anahtarını yeniler (ör. imaj yeniden yazıldığında). Eski kimlik bilgileri geçersiz olur.</summary>
    public async Task<CreatedDevice> ResetEnrollmentAsync(ClaimsPrincipal user, Guid deviceId, CancellationToken ct = default)
    {
        var device = await db.Devices.FirstAsync(d => d.Id == deviceId, ct);
        var token = Secrets.NewToken();
        device.EnrollmentTokenHash = Secrets.Hash(token);
        device.EnrollmentTokenExpiresAt = clock.GetUtcNow().AddDays(_p.EnrollmentTokenDays);
        device.ApiKeyHash = null;
        device.MqttPasswordHash = null;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, "Cihaz kayıt anahtarı yenilendi", nameof(Device), device.Id.ToString(), ct: ct);
        return new CreatedDevice(device.Id, token, device.EnrollmentTokenExpiresAt.Value);
    }

    /// <summary>Agent ilk açılışta çağırır. Token tek kullanımlıktır.</summary>
    public async Task<EnrollResponse> EnrollAsync(EnrollRequest req, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(req.EnrollmentToken)) throw new EnrollmentException("Kayıt anahtarı boş.");
        var hash = Secrets.Hash(req.EnrollmentToken.Trim());
        var device = await db.Devices.FirstOrDefaultAsync(d => d.EnrollmentTokenHash == hash, ct)
                     ?? throw new EnrollmentException("Kayıt anahtarı geçersiz.");
        if (device.Status == DeviceStatus.Retired) throw new EnrollmentException("Cihaz hizmet dışı.");
        if (device.EnrollmentTokenExpiresAt < clock.GetUtcNow()) throw new EnrollmentException("Kayıt anahtarının süresi dolmuş.");

        var apiKey = Secrets.NewToken();
        var mqttPassword = Secrets.NewToken(24);
        device.ApiKeyHash = Secrets.Hash(apiKey);
        device.MqttPasswordHash = Secrets.Hash(mqttPassword);
        device.EnrollmentTokenHash = null;
        device.EnrollmentTokenExpiresAt = null;
        device.SerialNumber = req.SerialNumber;
        device.AgentVersion = req.AgentVersion;
        device.EnrolledAt = clock.GetUtcNow();
        device.NetBirdHostname = $"gw-{device.Id:N}"[..15];

        NetBirdEnrollment? nb = null;
        if (netBird.Enabled)
        {
            var setupKey = await netBird.CreateSetupKeyAsync($"cihaz {device.Name} ({device.Id:N})", ct);
            nb = new NetBirdEnrollment(netBirdOptions.Value.ManagementUrl!, setupKey, device.NetBirdHostname);
        }
        else
        {
            log.LogWarning("NetBird ayarlı değil: cihaz {Device} tünelsiz kaydedildi.", device.Id);
        }

        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(null, "Cihaz kaydoldu", nameof(Device), device.Id.ToString(),
            $"Seri: {req.SerialNumber}, makine adı: {req.Hostname}, agent {req.AgentVersion}", ct: ct);

        return new EnrollResponse(device.Id, apiKey,
            new MqttSettings(_p.MqttHost, _p.MqttPort, _p.MqttUseTls, MqttUsername(device.Id), mqttPassword), nb);
    }

    public static string MqttUsername(Guid deviceId) => $"dev-{deviceId:N}";

    /// <summary>Agent HTTP isteklerinin kimlik doğrulaması.</summary>
    public async Task<Device?> AuthenticateAsync(Guid deviceId, string? apiKey, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(apiKey)) return null;
        var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId, ct);
        if (device is null || device.Status == DeviceStatus.Retired) return null;
        return Secrets.Verify(apiKey, device.ApiKeyHash) ? device : null;
    }

    public async Task<HeartbeatResponse> HeartbeatAsync(Device device, HeartbeatRequest hb, CancellationToken ct = default)
    {
        device.LastSeenAt = clock.GetUtcNow();
        device.AgentVersion = hb.AgentVersion;
        device.TunnelUp = hb.TunnelUp;
        device.CpuTemperatureC = hb.CpuTemperatureC;
        device.DiskUsedPercent = hb.DiskUsedPercent;
        device.BufferedMessages = hb.BufferedMessages;
        if (device.Status == DeviceStatus.Assigned) device.Status = DeviceStatus.Active;

        if (device.ApprovalSwitchOn != hb.ApprovalSwitchOn)
        {
            device.ApprovalSwitchOn = hb.ApprovalSwitchOn;
            await audit.WriteAsync(null, hb.ApprovalSwitchOn ? "Onay anahtarı AÇILDI" : "Onay anahtarı KAPATILDI",
                nameof(Device), device.Id.ToString(), ct: ct);
        }

        var ids = hb.Machines.Select(m => m.MachineId).ToList();
        var machines = await db.Machines.Where(m => m.DeviceId == device.Id && ids.Contains(m.Id)).ToListAsync(ct);
        foreach (var m in machines)
        {
            var s = hb.Machines.First(x => x.MachineId == m.Id);
            m.Connected = s.Connected;
            m.LastError = s.LastError;
            m.OrdersEnabled = s.OrdersEnabled;
        }
        await db.SaveChangesAsync(ct);
        return new HeartbeatResponse(device.ConfigVersion);
    }

    /// <summary>Makine ve şablonlardan cihazın çalışma ayarını üretir.</summary>
    public async Task<AgentConfig> BuildConfigAsync(Guid deviceId, CancellationToken ct = default)
    {
        var device = await db.Devices.AsNoTracking()
            .Include(d => d.Machines).ThenInclude(m => m.Template).ThenInclude(t => t!.Tags)
            .FirstAsync(d => d.Id == deviceId, ct);

        var machines = device.Machines
            .Where(m => m.DataCollectionEnabled)
            .OrderBy(m => m.Name)
            .Select(m => new MachineConfig(
                m.Id, m.Name, m.Protocol, m.Address, m.Port, m.Rack, m.Slot, m.CpuType, m.PollIntervalMs,
                (m.Template?.Tags ?? []).OrderBy(t => t.Name)
                    .Select(t => new TagConfig(t.Name, t.Address, t.DataType)).ToList()))
            .ToList();
        return new AgentConfig(device.ConfigVersion, machines);
    }

    /// <summary>Makine veya şablon değiştiğinde cihazın ayarı yeniden çekmesini sağlar.</summary>
    public async Task BumpConfigAsync(Guid deviceId, CancellationToken ct = default)
        => await db.Devices.Where(d => d.Id == deviceId)
            .ExecuteUpdateAsync(s => s.SetProperty(d => d.ConfigVersion, d => d.ConfigVersion + 1), ct);

    public async Task BumpConfigForTemplateAsync(Guid templateId, CancellationToken ct = default)
    {
        var deviceIds = await db.Machines.Where(m => m.TemplateId == templateId).Select(m => m.DeviceId).Distinct().ToListAsync(ct);
        foreach (var id in deviceIds) await BumpConfigAsync(id, ct);
    }

    public async Task AssignAsync(ClaimsPrincipal user, Guid deviceId, Guid? siteId, CancellationToken ct = default)
    {
        var device = await db.Devices.FirstAsync(d => d.Id == deviceId, ct);
        device.SiteId = siteId;
        if (siteId is null) device.Status = DeviceStatus.InStock;
        else if (device.Status == DeviceStatus.InStock) device.Status = DeviceStatus.Assigned;
        await db.SaveChangesAsync(ct);
        var customerId = siteId is null ? (Guid?)null
            : await db.Sites.Where(s => s.Id == siteId).Select(s => (Guid?)s.CustomerId).FirstAsync(ct);
        await audit.WriteAsync(user, siteId is null ? "Cihaz stoğa alındı" : "Cihaz sahaya atandı",
            nameof(Device), deviceId.ToString(), siteId?.ToString(), customerId, ct);
    }

    /// <summary>Hizmet dışı: tüm kimlik bilgileri iptal, NetBird eşi silinir.</summary>
    public async Task RetireAsync(ClaimsPrincipal user, Guid deviceId, CancellationToken ct = default)
    {
        var device = await db.Devices.FirstAsync(d => d.Id == deviceId, ct);
        device.Status = DeviceStatus.Retired;
        device.ApiKeyHash = null;
        device.MqttPasswordHash = null;
        device.EnrollmentTokenHash = null;
        if (netBird.Enabled && device.NetBirdPeerId is { } peer)
        {
            try { await netBird.DeletePeerAsync(peer, ct); }
            catch (Exception ex) { log.LogWarning(ex, "NetBird eşi silinemedi: {Peer}", peer); }
        }
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync(user, "Cihaz hizmet dışı bırakıldı", nameof(Device), deviceId.ToString(), ct: ct);
    }
}
