using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using IotPlatform.Web.Services;
using Microsoft.EntityFrameworkCore;

namespace IotPlatform.Web.Endpoints;

/// <summary>3D model dosyaları. wwwroot'ta durmaz; yalnızca makineyi görebilen kullanıcı indirebilir.</summary>
public static class Model3DEndpoints
{
    public static IEndpointRouteBuilder MapModel3DEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/3d/{machineId:guid}", async (HttpContext ctx, Guid machineId, AccessScope scope,
            ApplicationDbContext db, IWebHostEnvironment env, CancellationToken ct) =>
        {
            var machine = await db.Machines.AsNoTracking().Where(m => m.Id == machineId)
                .Select(m => new { m.DeviceId, Model = m.Template!.Model3D }).FirstOrDefaultAsync(ct);
            if (machine is null || MachineModels.Find(machine.Model) is not { } model
                || !await scope.CanSeeDeviceAsync(ctx.User, machine.DeviceId, ct)) return Results.NotFound();

            var file = new FileInfo(Path.Combine(env.ContentRootPath, "Models3D", $"{model.Id}.glb"));
            if (!file.Exists) return Results.NotFound();
            ctx.Response.Headers.CacheControl = "private, no-cache";
            return Results.File(file.FullName, "model/gltf-binary", lastModified: file.LastWriteTimeUtc);
        }).RequireAuthorization();
        return app;
    }
}
