namespace IotPlatform.Web.Services;

public sealed class PlatformOptions
{
    public const string Section = "Platform";
    /// <summary>Cihazların bağlanacağı MQTT adresi (NetBird tüneli içinden merkez sunucunun IP'si önerilir).</summary>
    public string MqttHost { get; set; } = "127.0.0.1";
    public int MqttPort { get; set; } = 1883;
    public bool MqttUseTls { get; set; }
    public int EnrollmentTokenDays { get; set; } = 30;
    public int DefaultSessionMinutes { get; set; } = 120;
    /// <summary>Makinede onay anahtarı kapalıyken uzak erişimi engelle.</summary>
    public bool RequireApprovalSwitch { get; set; } = true;
}

public sealed class MqttIngestOptions
{
    public const string Section = "MqttIngest";
    public bool Enabled { get; set; }
    public string Host { get; set; } = "127.0.0.1";
    public int Port { get; set; } = 1883;
    public string Username { get; set; } = "platform";
    public string Password { get; set; } = "";
    /// <summary>Bu kadar saniyede bir sayısal değerler geçmişe yazılır.</summary>
    public int HistoryIntervalSeconds { get; set; } = 10;
    /// <summary>EMQX HTTP kimlik doğrulamasında platformun kendi kullanıcısı için paylaşılan sır.</summary>
    public string? EmqxWebhookSecret { get; set; }
}

public sealed class NetBirdOptions
{
    public const string Section = "NetBird";
    /// <summary>Boşsa NetBird entegrasyonu kapalıdır (simülasyon modu).</summary>
    public string? ManagementUrl { get; set; }
    /// <summary>NetBird panelinde bir servis kullanıcısı için oluşturulan Personal Access Token.</summary>
    public string? ApiToken { get; set; }
    /// <summary>Cihazların otomatik ekleneceği grup kimliği (ör. 'sahalar').</summary>
    public string? DevicesGroupId { get; set; }
    public int SetupKeyValidityDays { get; set; } = 30;

    public bool Enabled => !string.IsNullOrWhiteSpace(ManagementUrl) && !string.IsNullOrWhiteSpace(ApiToken);
}
