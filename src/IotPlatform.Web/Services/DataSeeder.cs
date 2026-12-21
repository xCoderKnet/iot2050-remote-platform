using IotPlatform.Contracts;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace IotPlatform.Web.Services;

/// <summary>Veritabanını hazırlar, rolleri ve ilk Süper Admin'i oluşturur.</summary>
public static class DataSeeder
{
    public static async Task SeedAsync(IServiceProvider services, IConfiguration config, bool isSqlite)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<ApplicationDbContext>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger("DataSeeder");

        if (isSqlite) await db.Database.EnsureCreatedAsync();
        else await db.Database.MigrateAsync();

        var roles = sp.GetRequiredService<RoleManager<IdentityRole>>();
        foreach (var role in Roles.All)
            if (!await roles.RoleExistsAsync(role)) await roles.CreateAsync(new IdentityRole(role));

        var email = config["Seed:AdminEmail"];
        var password = config["Seed:AdminPassword"];
        var users = sp.GetRequiredService<UserManager<ApplicationUser>>();
        if (!string.IsNullOrEmpty(email) && !string.IsNullOrEmpty(password) && await users.FindByEmailAsync(email) is null)
        {
            var admin = new ApplicationUser { UserName = email, Email = email, EmailConfirmed = true, FullName = "Süper Admin" };
            var result = await users.CreateAsync(admin, password);
            if (result.Succeeded)
            {
                await users.AddToRoleAsync(admin, Roles.SuperAdmin);
                log.LogInformation("İlk Süper Admin oluşturuldu: {Email}", email);
            }
            else log.LogError("Süper Admin oluşturulamadı: {Errors}", string.Join("; ", result.Errors.Select(e => e.Description)));
        }

        if (config.GetValue<bool>("Seed:DemoData") && !await db.MachineTemplates.AnyAsync())
        {
            db.MachineTemplates.Add(new MachineTemplate
            {
                Name = "Örnek Makine (S7-1500)",
                Description = "Demo şablon",
                Tags =
                [
                    new TemplateTag { Name = "sicaklik", Address = "DB1.DBD0", DataType = TagDataType.Real, Unit = "°C" },
                    new TemplateTag { Name = "basinc", Address = "DB1.DBD4", DataType = TagDataType.Real, Unit = "bar" },
                    new TemplateTag { Name = "calisiyor", Address = "DB1.DBX8.0", DataType = TagDataType.Bool },
                    new TemplateTag { Name = "uretim_adedi", Address = "DB1.DBD10", DataType = TagDataType.DInt, Unit = "adet" }
                ]
            });
            await db.SaveChangesAsync();
        }
    }
}
