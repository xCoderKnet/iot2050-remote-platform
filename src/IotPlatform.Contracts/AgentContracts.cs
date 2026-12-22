namespace IotPlatform.Contracts;

/// <summary>Agent ile platform arasındaki HTTP sözleşmeleri.</summary>
public static class AgentApi
{
    public const string EnrollPath = "/api/agent/enroll";
    public const string HeartbeatPath = "/api/agent/heartbeat";
    public const string ConfigPath = "/api/agent/config";
    /// <summary>GET ?wait=sn: cihazın bitmemiş emirleri. {id}/file: dosya, {id}/status: durum bildirimi.</summary>
    public const string OrdersPath = "/api/agent/orders";
    public const string DeviceIdHeader = "X-Device-Id";
    public const string ApiKeyHeader = "X-Device-Key";

    /// <summary>MQTT konu yapısı: iot/{cihazId}/{makineId}</summary>
    public static string TelemetryTopic(Guid deviceId, Guid machineId) => $"iot/{deviceId:N}/{machineId:N}";
    public const string TelemetryTopicFilter = "iot/+/+";
}

/// <summary>Atölyede cihazın ilk kaydı. Token panelde cihaz oluşturulurken üretilir.</summary>
public sealed record EnrollRequest(string EnrollmentToken, string SerialNumber, string Hostname, string AgentVersion);

public sealed record EnrollResponse(
    Guid DeviceId,
    string ApiKey,
    MqttSettings Mqtt,
    NetBirdEnrollment? NetBird);

public sealed record MqttSettings(string Host, int Port, bool UseTls, string Username, string Password);

public sealed record NetBirdEnrollment(string ManagementUrl, string SetupKey, string Hostname);

public sealed record HeartbeatRequest(
    string AgentVersion,
    bool TunnelUp,
    bool ApprovalSwitchOn,
    double? CpuTemperatureC,
    double? DiskUsedPercent,
    long UptimeSeconds,
    int BufferedMessages,
    IReadOnlyList<MachineConnectionStatus> Machines);

/// <summary>OrdersEnabled: cihazın yerel ayarı bu makineye iş emri yazmaya izin veriyor.</summary>
public sealed record MachineConnectionStatus(Guid MachineId, bool Connected, string? LastError, bool OrdersEnabled = false);

public sealed record HeartbeatResponse(int ConfigVersion);

/// <summary>Cihazın çalışma ayarı. Platformda makine ve şablonlardan üretilir.</summary>
public sealed record AgentConfig(int Version, IReadOnlyList<MachineConfig> Machines);

public sealed record MachineConfig(
    Guid MachineId,
    string Name,
    PlcProtocol Protocol,
    string Address,
    int Port,
    int Rack,
    int Slot,
    PlcCpuType CpuType,
    int PollIntervalMs,
    IReadOnlyList<TagConfig> Tags);

/// <summary>Address: S7'de DB adresi (DB1.DBD0), OPC UA'da NodeId (ns=2;s=/Channel/...).</summary>
public sealed record TagConfig(string Name, string Address, TagDataType DataType);

/// <summary>Simulated: gerçek makine yok, agent değer üretir ve iş emrini kendisi cevaplar.</summary>
public enum PlcProtocol { S7 = 0, ModbusTcp = 1, OpcUa = 2, Simulated = 3 }

public enum PlcCpuType { S7200 = 0, S7300 = 10, S7400 = 20, S71200 = 30, S71500 = 40 }

/// <summary>PLC tag tipi. UInt için Word, UDInt için DWord kullanın; LReal 8 bayttır (ör. DB1.DBB4 ya da DB1.DBD4).</summary>
public enum TagDataType { Bool = 0, Int = 1, DInt = 2, Real = 3, Word = 4, DWord = 5, Byte = 6, LReal = 7 }

/// <summary>MQTT ile gönderilen veri paketi.</summary>
public sealed record TelemetryMessage(long Ts, Dictionary<string, object?> Values);

/// <summary>İş emri durumu. Sadece ileri gider; Rejected, Completed, Failed, Cancelled son durumdur.</summary>
public enum WorkOrderStatus
{
    /// <summary>Sunucuda bekliyor, cihaz henüz almadı.</summary>
    Pending = 0,
    /// <summary>Cihaz aldı, dosya doğrulandı; makineye yazılmak üzere.</summary>
    OnDevice = 1,
    /// <summary>Makineye yazıldı, cevap bekleniyor.</summary>
    Written = 2,
    Accepted = 3,
    Completed = 4,
    Rejected = 5,
    Failed = 6,
    /// <summary>Süresinde cevap gelmedi, sonuç belirsiz. Geç gelen gerçek cevap bu durumu düzeltir.</summary>
    TimedOut = 7,
    Cancelled = 8
}

/// <summary>Siradaki: makine sırada hangi malzeme varsa onu kullanır.</summary>
public enum WorkMaterial { Siradaki = 0, Boru = 1, Profil = 2, Sac = 3 }

/// <summary>Cihaza giden iş emri. Sequence makine başına artar; aynı emrin iki kez işlenmesini engeller.</summary>
public sealed record WorkOrderDto(Guid Id, Guid MachineId, int Sequence, string OrderNo, WorkMaterial Material,
    double PartLengthMm, int Quantity, string? FileName, long FileSize, string? FileSha256, WorkOrderStatus Status, bool CancelRequested = false);

/// <summary>CancelHandled: iptal isteği sonuçlandı (makine kabul ya da ret verdi).</summary>
public sealed record WorkOrderStatusUpdate(WorkOrderStatus Status, int? ResultCode, string? Message, int? Produced, bool CancelHandled = false);
