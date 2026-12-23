using IotPlatform.Contracts;

namespace IotPlatform.Web.Data;

/// <summary>Makineyi satın alan firma (kiracı).</summary>
public class Customer
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? ContactEmail { get; set; }
    public string? Phone { get; set; }
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<Site> Sites { get; set; } = [];
}

/// <summary>Müşterinin fabrikası / lokasyonu.</summary>
public class Site
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public string Name { get; set; } = "";
    public string? Address { get; set; }
    public List<Device> Devices { get; set; } = [];
}

/// <summary>Aynı modeldeki makineler için tag listesi şablonu.</summary>
public class MachineTemplate
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public PlcProtocol Protocol { get; set; } = PlcProtocol.S7;
    public PlcCpuType CpuType { get; set; } = PlcCpuType.S71500;
    public int PollIntervalMs { get; set; } = 1000;
    /// <summary>Canlı değerlerin yanında gösterilecek 3D model (MachineModels.Id); boşsa 3D yok.</summary>
    public string? Model3D { get; set; }
    public List<TemplateTag> Tags { get; set; } = [];
}

public class TemplateTag
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid TemplateId { get; set; }
    public string Name { get; set; } = "";
    /// <summary>S7 adresi (DB1.DBD0, DB1.DBX8.0, MW10) ya da OPC UA NodeId (ns=2;s=/Channel/Parameter/R[u1,10]).</summary>
    public string Address { get; set; } = "";
    public TagDataType DataType { get; set; } = TagDataType.Real;
    public string? Unit { get; set; }
}

public enum DeviceStatus { InStock = 0, Assigned = 1, Active = 2, Retired = 9 }

/// <summary>Sahadaki IOT2050 ağ geçidi.</summary>
public class Device
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public string? SerialNumber { get; set; }
    public DeviceStatus Status { get; set; } = DeviceStatus.InStock;

    public Guid? SiteId { get; set; }
    public Site? Site { get; set; }

    // Kimlik bilgileri (sadece özetleri saklanır)
    public string? EnrollmentTokenHash { get; set; }
    public DateTimeOffset? EnrollmentTokenExpiresAt { get; set; }
    public string? ApiKeyHash { get; set; }
    public string? MqttPasswordHash { get; set; }
    public DateTimeOffset? EnrolledAt { get; set; }

    // NetBird
    public string? NetBirdHostname { get; set; }
    public string? NetBirdPeerId { get; set; }
    /// <summary>Cihazın NetBird grubu (cihazın kendisine erişim için).</summary>
    public string? NetBirdGroupId { get; set; }
    /// <summary>Makine ağını temsil eden NetBird Network kaynağı (routing peer = bu cihaz).</summary>
    public string? NetBirdResourceId { get; set; }

    // Son durum (kalp atışından)
    public DateTimeOffset? LastSeenAt { get; set; }
    public string? AgentVersion { get; set; }
    public bool TunnelUp { get; set; }
    public bool ApprovalSwitchOn { get; set; }
    public double? CpuTemperatureC { get; set; }
    public double? DiskUsedPercent { get; set; }
    public int BufferedMessages { get; set; }

    public int ConfigVersion { get; set; } = 1;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<Machine> Machines { get; set; } = [];

    public static readonly TimeSpan OnlineWindow = TimeSpan.FromSeconds(90);
    public bool IsOnline(DateTimeOffset now) => LastSeenAt is { } t && now - t < OnlineWindow;
}

/// <summary>Cihaza bağlı makine (PLC). Bir cihaza birden çok makine bağlanabilir.</summary>
public class Machine
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid DeviceId { get; set; }
    public Device Device { get; set; } = null!;
    public string Name { get; set; } = "";
    public string? SerialNumber { get; set; }

    public Guid? TemplateId { get; set; }
    public MachineTemplate? Template { get; set; }

    public PlcProtocol Protocol { get; set; } = PlcProtocol.S7;
    public PlcCpuType CpuType { get; set; } = PlcCpuType.S71500;
    /// <summary>PLC'nin makine ağındaki IP adresi.</summary>
    public string Address { get; set; } = "192.168.0.1";
    public int Port { get; set; } = 102;
    public int Rack { get; set; }
    public int Slot { get; set; } = 1;
    public int PollIntervalMs { get; set; } = 1000;
    /// <summary>Uzak erişimde açılacak TCP portları, virgülle (ör. "102,80,443,5900").</summary>
    public string RemoteAccessPorts { get; set; } = "102,80,443,5900";

    public bool DataCollectionEnabled { get; set; } = true;
    public bool Connected { get; set; }
    /// <summary>Cihaz bu makineye iş emri yazabiliyor (cihazın yerel ayarı, kalp atışından).</summary>
    public bool OrdersEnabled { get; set; }
    public string? LastError { get; set; }
}

/// <summary>Servis teknisyeninin erişebileceği müşteriler.</summary>
public class TechnicianAssignment
{
    public string UserId { get; set; } = "";
    public Guid CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
}

/// <summary>Panelden makineye gönderilen iş emri. Makineyi başlatmaz; başlatma operatördedir.</summary>
public class WorkOrder
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    /// <summary>Makine başına artan sıra numarası.</summary>
    public int Sequence { get; set; }
    public string OrderNo { get; set; } = "";
    public WorkMaterial Material { get; set; } = WorkMaterial.Boru;
    public double PartLengthMm { get; set; }
    public int Quantity { get; set; }
    public string? FileName { get; set; }
    public long FileSize { get; set; }
    public string? FileSha256 { get; set; }
    public WorkOrderStatus Status { get; set; }
    /// <summary>Makinede başlatılmayı bekleyen emir için iptal istendi; sonucu makine belirler.</summary>
    public bool CancelRequested { get; set; }
    public int? ResultCode { get; set; }
    public string? Message { get; set; }
    public int Produced { get; set; }
    public string? UserId { get; set; }
    public string UserName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

/// <summary>İş emrinin dosyası. Listelerde yüklenmesin diye ayrı tabloda.</summary>
public class WorkOrderFile
{
    public Guid WorkOrderId { get; set; }
    public WorkOrder WorkOrder { get; set; } = null!;
    public byte[] Content { get; set; } = [];
}

public enum RemoteSessionStatus { Active = 0, Closed = 1, Expired = 2, Failed = 3 }

/// <summary>"Bağlan" ile açılan süreli uzak erişim oturumu.</summary>
public class RemoteSession
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string UserId { get; set; } = "";
    public string UserName { get; set; } = "";
    public Guid MachineId { get; set; }
    public Machine Machine { get; set; } = null!;
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? EndedAt { get; set; }
    public string? NetBirdPolicyId { get; set; }
    public RemoteSessionStatus Status { get; set; }
    public string? Note { get; set; }
}

/// <summary>Denetim kaydı: kim, ne zaman, ne yaptı.</summary>
public class AuditLog
{
    public long Id { get; set; }
    public DateTimeOffset At { get; set; } = DateTimeOffset.UtcNow;
    public string? UserId { get; set; }
    public string UserName { get; set; } = "";
    public Guid? CustomerId { get; set; }
    public string Action { get; set; } = "";
    public string? TargetType { get; set; }
    public string? TargetId { get; set; }
    public string? Details { get; set; }
}

/// <summary>Her tag'in son değeri (canlı ekran için).</summary>
public class TagLatestValue
{
    public Guid MachineId { get; set; }
    public string TagName { get; set; } = "";
    public string ValueJson { get; set; } = "null";
    public DateTimeOffset Timestamp { get; set; }
}

/// <summary>Sayısal tag geçmişi (grafikler). Üretimde PostgreSQL + TimescaleDB hypertable önerilir.</summary>
public class TagSample
{
    public long Id { get; set; }
    public Guid MachineId { get; set; }
    public string TagName { get; set; } = "";
    public DateTimeOffset Timestamp { get; set; }
    public double Value { get; set; }
}
