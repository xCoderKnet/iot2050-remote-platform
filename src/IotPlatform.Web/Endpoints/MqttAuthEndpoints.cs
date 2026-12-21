using IotPlatform.Web.Data;
using IotPlatform.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace IotPlatform.Web.Endpoints;

/// <summary>
/// EMQX HTTP kimlik doğrulama ve yetkilendirme uçları.
/// EMQX'te: Authentication → HTTP Server → POST {platform}/api/mqtt/auth  gövde: {"username":"${username}","password":"${password}"}
///          Authorization  → HTTP Server → POST {platform}/api/mqtt/acl   gövde: {"username":"${username}","topic":"${topic}","action":"${action}"}
/// Başlık: X-Emqx-Secret = MqttIngest:EmqxWebhookSecret
/// </summary>
public static class MqttAuthEndpoints
{
    public sealed record AuthRequest(string? Username, string? Password);
    public sealed record AclRequest(string? Username, string? Topic, string? Action);

    public static IEndpointRouteBuilder MapMqttAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/mqtt").DisableAntiforgery();

        g.MapPost("/auth", async (HttpContext ctx, AuthRequest req, ApplicationDbContext db, IOptions<MqttIngestOptions> o, CancellationToken ct) =>
        {
            if (!SecretOk(ctx, o.Value)) return Results.Unauthorized();
            if (req.Username == o.Value.Username && !string.IsNullOrEmpty(o.Value.Password) && req.Password == o.Value.Password)
                return Results.Ok(new { result = "allow", is_superuser = false });

            if (TryDevice(req.Username, out var deviceId) && !string.IsNullOrEmpty(req.Password))
            {
                var hash = await db.Devices.Where(d => d.Id == deviceId && d.Status != DeviceStatus.Retired)
                    .Select(d => d.MqttPasswordHash).FirstOrDefaultAsync(ct);
                if (Secrets.Verify(req.Password, hash)) return Results.Ok(new { result = "allow", is_superuser = false });
            }
            return Results.Ok(new { result = "deny" });
        });

        g.MapPost("/acl", (HttpContext ctx, AclRequest req, IOptions<MqttIngestOptions> o) =>
        {
            if (!SecretOk(ctx, o.Value)) return Results.Unauthorized();
            return Results.Ok(new { result = IsAllowed(req, o.Value.Username) ? "allow" : "deny" });
        });
        return app;
    }

    /// <summary>Cihaz sadece kendi konusuna yazar; platform her şeyi okur.</summary>
    public static bool IsAllowed(AclRequest req, string platformUser)
    {
        if (req.Username == platformUser) return req.Action == "subscribe" && req.Topic is "iot/+/+" or "iot/#";
        if (!TryDevice(req.Username, out var deviceId) || req.Topic is null) return false;
        return req.Action == "publish" && req.Topic.StartsWith($"iot/{deviceId:N}/", StringComparison.Ordinal)
                                       && !req.Topic.Contains('+') && !req.Topic.Contains('#');
    }

    private static bool TryDevice(string? username, out Guid id)
    {
        id = Guid.Empty;
        return username is not null && username.StartsWith("dev-", StringComparison.Ordinal)
               && Guid.TryParseExact(username[4..], "N", out id);
    }

    private static bool SecretOk(HttpContext ctx, MqttIngestOptions o) =>
        string.IsNullOrEmpty(o.EmqxWebhookSecret) || ctx.Request.Headers["X-Emqx-Secret"] == o.EmqxWebhookSecret;
}
