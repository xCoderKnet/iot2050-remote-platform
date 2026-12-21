using System.Security.Claims;
using IotPlatform.Web.Data;

namespace IotPlatform.Web.Services;

public sealed class AuditService(ApplicationDbContext db)
{
    public async Task WriteAsync(ClaimsPrincipal? user, string action, string? targetType = null, string? targetId = null,
        string? details = null, Guid? customerId = null, CancellationToken ct = default)
    {
        db.AuditLogs.Add(new AuditLog
        {
            UserId = user?.FindFirstValue(ClaimTypes.NameIdentifier),
            UserName = user?.Identity?.Name ?? "sistem",
            Action = action,
            TargetType = targetType,
            TargetId = targetId,
            Details = details,
            CustomerId = customerId
        });
        await db.SaveChangesAsync(ct);
    }
}
