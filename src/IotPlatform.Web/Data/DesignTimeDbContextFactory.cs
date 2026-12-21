using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace IotPlatform.Web.Data;

/// <summary>
/// 'dotnet ef migrations add' PostgreSQL için migration üretsin diye.
/// Geliştirmede SQLite kullanılır ve şema otomatik oluşturulur (EnsureCreated).
/// </summary>
public class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseNpgsql("Host=localhost;Database=iotplatform;Username=iot;Password=design")
            .Options;
        return new ApplicationDbContext(options);
    }
}
