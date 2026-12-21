using IotPlatform.Contracts;
using IotPlatform.Web.Data;
using IotPlatform.Web.Services;

namespace IotPlatform.Web.Endpoints;

/// <summary>IOT2050 agent'ının çağırdığı HTTP uçları.</summary>
public static class AgentEndpoints
{
    public static IEndpointRouteBuilder MapAgentEndpoints(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/agent").DisableAntiforgery();

        g.MapPost("/enroll", async (EnrollRequest req, DeviceService devices, CancellationToken ct) =>
        {
            try { return Results.Ok(await devices.EnrollAsync(req, ct)); }
            catch (EnrollmentException ex) { return Results.Problem(ex.Message, statusCode: StatusCodes.Status403Forbidden); }
        }).RequireRateLimiting("agent-enroll");

        g.MapPost("/heartbeat", async (HttpContext ctx, HeartbeatRequest hb, DeviceService devices, CancellationToken ct) =>
        {
            var device = await AuthenticateAsync(ctx, devices, ct);
            return device is null ? Results.Unauthorized() : Results.Ok(await devices.HeartbeatAsync(device, hb, ct));
        });

        g.MapGet("/config", async (HttpContext ctx, DeviceService devices, CancellationToken ct) =>
        {
            var device = await AuthenticateAsync(ctx, devices, ct);
            return device is null ? Results.Unauthorized() : Results.Ok(await devices.BuildConfigAsync(device.Id, ct));
        });

        return app;
    }

    private static async Task<Device?> AuthenticateAsync(HttpContext ctx, DeviceService devices, CancellationToken ct)
    {
        if (!Guid.TryParse(ctx.Request.Headers[AgentApi.DeviceIdHeader], out var id)) return null;
        return await devices.AuthenticateAsync(id, ctx.Request.Headers[AgentApi.ApiKeyHeader], ct);
    }
}
