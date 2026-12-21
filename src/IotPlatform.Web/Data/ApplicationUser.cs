using Microsoft.AspNetCore.Identity;

namespace IotPlatform.Web.Data;

public class ApplicationUser : IdentityUser
{
    public string FullName { get; set; } = "";

    /// <summary>Müşteri Yöneticisi ve Müşteri Operatörü için bağlı olduğu müşteri.</summary>
    public Guid? CustomerId { get; set; }
    public Customer? Customer { get; set; }

    public bool IsActive { get; set; } = true;

    /// <summary>Teknisyenin NetBird panelindeki kişisel grubunun kimliği (PC'si bu grupta). "Bağlan" bu gruba izin açar.</summary>
    public string? NetBirdGroupId { get; set; }
}
