namespace IotPlatform.Agent;

public sealed class AgentOptions
{
    public const string Section = "Agent";

    /// <summary>Platform adresi, ör. https://panel.ornek.com</summary>
    public string PlatformUrl { get; set; } = "https://localhost:7100";
    /// <summary>Panelde cihaz oluşturulurken verilen tek seferlik kayıt anahtarı.</summary>
    public string? EnrollmentToken { get; set; }
    /// <summary>Kimlik, ayar ve veri tamponu burada tutulur.</summary>
    public string DataDirectory { get; set; } = "/var/lib/iot-agent";
    public int HeartbeatSeconds { get; set; } = 30;
    /// <summary>İnternet kesikken tamponda tutulacak en fazla mesaj.</summary>
    public int MaxBufferedMessages { get; set; } = 500_000;
    public string NetBirdCommand { get; set; } = "netbird";
    /// <summary>Geliştirme için: sertifika doğrulamasını kapatır. Sahada ASLA true yapmayın.</summary>
    public bool AllowInvalidCertificates { get; set; }
    public ApprovalSwitchOptions ApprovalSwitch { get; set; } = new();
}

/// <summary>Fabrika onay anahtarı: dijital giriş kapalıyken uzak erişim tüneli kapatılır.</summary>
public sealed class ApprovalSwitchOptions
{
    public bool Enabled { get; set; }
    public int GpioChip { get; set; }
    public int Line { get; set; }
    /// <summary>Anahtar açıkken okunan seviye yüksek (1) mi?</summary>
    public bool ActiveHigh { get; set; } = true;
    public int PollMilliseconds { get; set; } = 1000;
}
