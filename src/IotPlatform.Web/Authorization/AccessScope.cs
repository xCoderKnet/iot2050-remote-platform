using System.Security.Claims;
using IotPlatform.Web.Data;
using Microsoft.EntityFrameworkCore;

namespace IotPlatform.Web.Authorization;

/// <summary>Kullanıcının görebileceği müşteriler. Çok kiracılı ayrımın tek kaynağı.</summary>
public sealed class AccessScope(ApplicationDbContext db)
{
    /// <summary>null = hepsi (Süper Admin). Aksi halde izin verilen müşteri listesi.</summary>
    public async Task<HashSet<Guid>?> VisibleCustomerIdsAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        if (user.IsInRole(Roles.SuperAdmin)) return null;
        var userId = user.FindFirstValue(ClaimTypes.NameIdentifier);
        if (userId is null) return [];

        if (user.IsInRole(Roles.Technician))
        {
            var ids = await db.TechnicianAssignments.Where(a => a.UserId == userId)
                .Select(a => a.CustomerId).ToListAsync(ct);
            return [.. ids];
        }

        var customerId = await db.Users.Where(u => u.Id == userId).Select(u => u.CustomerId).FirstOrDefaultAsync(ct);
        return customerId is { } c ? [c] : [];
    }

    public async Task<IQueryable<Device>> DevicesAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var ids = await VisibleCustomerIdsAsync(user, ct);
        var q = db.Devices.AsQueryable();
        // Stoktaki (müşteriye atanmamış) cihazları sadece Süper Admin ve teknisyen görür.
        if (ids is null) return q;
        var isTech = user.IsInRole(Roles.Technician);
        return q.Where(d => (d.Site != null && ids.Contains(d.Site.CustomerId)) || (isTech && d.SiteId == null));
    }

    public async Task<bool> CanSeeDeviceAsync(ClaimsPrincipal user, Guid deviceId, CancellationToken ct = default)
        => await (await DevicesAsync(user, ct)).AnyAsync(d => d.Id == deviceId, ct);

    public async Task<IQueryable<Customer>> CustomersAsync(ClaimsPrincipal user, CancellationToken ct = default)
    {
        var ids = await VisibleCustomerIdsAsync(user, ct);
        return ids is null ? db.Customers : db.Customers.Where(c => ids.Contains(c.Id));
    }
}
