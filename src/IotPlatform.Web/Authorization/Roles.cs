namespace IotPlatform.Web.Authorization;

/// <summary>Platform rolleri. Hiyerarşi: Admin → Müşteri → Saha → Cihaz → Makine.</summary>
public static class Roles
{
    public const string SuperAdmin = "SuperAdmin";
    public const string Technician = "Technician";
    public const string CustomerAdmin = "CustomerAdmin";
    public const string CustomerOperator = "CustomerOperator";

    public static readonly string[] All = [SuperAdmin, Technician, CustomerAdmin, CustomerOperator];

    public static string DisplayName(string role) => role switch
    {
        SuperAdmin => "Süper Admin",
        Technician => "Servis Teknisyeni",
        CustomerAdmin => "Müşteri Yöneticisi",
        CustomerOperator => "Müşteri Operatörü",
        _ => role
    };
}

/// <summary>Yetki politikası adları (Program.cs içinde tanımlanır).</summary>
public static class Policies
{
    /// <summary>Müşteri, saha, şablon tanımlama.</summary>
    public const string ManagePlatform = nameof(ManagePlatform);
    /// <summary>Cihaz tanımlama, bağlama, çıkarma; makine ekleme.</summary>
    public const string ManageDevices = nameof(ManageDevices);
    /// <summary>Kullanıcı yönetimi (Süper Admin hepsi, Müşteri Yöneticisi kendi firması).</summary>
    public const string ManageUsers = nameof(ManageUsers);
    /// <summary>Uzak erişim ve dosya transferi.</summary>
    public const string RemoteAccess = nameof(RemoteAccess);
    /// <summary>Denetim kaydını görme.</summary>
    public const string ViewAudit = nameof(ViewAudit);
}
