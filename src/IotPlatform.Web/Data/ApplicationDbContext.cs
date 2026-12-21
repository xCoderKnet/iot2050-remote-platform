using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace IotPlatform.Web.Data;

public class ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : IdentityDbContext<ApplicationUser>(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Site> Sites => Set<Site>();
    public DbSet<MachineTemplate> MachineTemplates => Set<MachineTemplate>();
    public DbSet<TemplateTag> TemplateTags => Set<TemplateTag>();
    public DbSet<Device> Devices => Set<Device>();
    public DbSet<Machine> Machines => Set<Machine>();
    public DbSet<TechnicianAssignment> TechnicianAssignments => Set<TechnicianAssignment>();
    public DbSet<RemoteSession> RemoteSessions => Set<RemoteSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<TagLatestValue> TagLatestValues => Set<TagLatestValue>();
    public DbSet<TagSample> TagSamples => Set<TagSample>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<Customer>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.Name);
        });
        b.Entity<Site>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasOne(x => x.Customer).WithMany(x => x.Sites).HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<MachineTemplate>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasMany(x => x.Tags).WithOne().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<TemplateTag>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(100).IsRequired();
            e.Property(x => x.Address).HasMaxLength(100).IsRequired();
        });
        b.Entity<Device>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasIndex(x => x.SerialNumber);
            e.HasIndex(x => x.EnrollmentTokenHash);
            e.HasOne(x => x.Site).WithMany(x => x.Devices).HasForeignKey(x => x.SiteId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<Machine>(e =>
        {
            e.Property(x => x.Name).HasMaxLength(200).IsRequired();
            e.HasOne(x => x.Device).WithMany(x => x.Machines).HasForeignKey(x => x.DeviceId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Template).WithMany().HasForeignKey(x => x.TemplateId).OnDelete(DeleteBehavior.SetNull);
        });
        b.Entity<ApplicationUser>(e =>
        {
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Restrict);
        });
        b.Entity<TechnicianAssignment>(e =>
        {
            e.HasKey(x => new { x.UserId, x.CustomerId });
            e.HasOne(x => x.Customer).WithMany().HasForeignKey(x => x.CustomerId).OnDelete(DeleteBehavior.Cascade);
        });
        b.Entity<RemoteSession>(e =>
        {
            e.HasOne(x => x.Machine).WithMany().HasForeignKey(x => x.MachineId).OnDelete(DeleteBehavior.Cascade);
            e.HasIndex(x => new { x.Status, x.ExpiresAt });
        });
        b.Entity<AuditLog>(e =>
        {
            e.HasIndex(x => x.At);
            e.HasIndex(x => x.CustomerId);
        });
        b.Entity<TagLatestValue>(e => e.HasKey(x => new { x.MachineId, x.TagName }));
        b.Entity<TagSample>(e => e.HasIndex(x => new { x.MachineId, x.TagName, x.Timestamp }));

        // SQLite DateTimeOffset sıralama/karşılaştırma desteklemez: geliştirme için sayıya çevir.
        if (Database.IsSqlite())
        {
            foreach (var entity in b.Model.GetEntityTypes())
            foreach (var prop in entity.GetProperties()
                         .Where(p => p.ClrType == typeof(DateTimeOffset) || p.ClrType == typeof(DateTimeOffset?)))
            {
                prop.SetValueConverter(new DateTimeOffsetToBinaryConverter());
            }
        }
    }
}
