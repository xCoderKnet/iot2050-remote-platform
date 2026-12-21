using System.Device.Gpio;
using System.Device.Gpio.Drivers;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>
/// Fabrika onay anahtarı. Anahtar kapalıyken NetBird tüneli kapatılır, açılınca tekrar açılır.
/// Anahtar kullanılmıyorsa (Enabled=false) uzak erişim her zaman açık sayılır.
/// </summary>
public sealed class ApprovalSwitchService(IOptions<AgentOptions> options, NetBirdControl netBird, ILogger<ApprovalSwitchService> log)
    : BackgroundService
{
    private readonly ApprovalSwitchOptions _o = options.Value.ApprovalSwitch;
    public bool IsOn { get; private set; } = !options.Value.ApprovalSwitch.Enabled;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_o.Enabled) return;

        GpioController gpio;
        try
        {
            gpio = new GpioController(new LibGpiodDriver(_o.GpioChip));
            gpio.OpenPin(_o.Line, PinMode.Input);
        }
        catch (Exception ex)
        {
            log.LogError("Onay anahtarı GPIO açılamadı (chip {Chip}, hat {Line}): {Message}. Güvenlik için tünel kapalı tutuluyor.",
                _o.GpioChip, _o.Line, ex.Message);
            IsOn = false;
            await netBird.DownAsync(stoppingToken);
            return;
        }

        using (gpio)
        {
            bool? last = null;
            while (!stoppingToken.IsCancellationRequested)
            {
                var high = gpio.Read(_o.Line) == PinValue.High;
                var on = high == _o.ActiveHigh;
                if (on != last)
                {
                    IsOn = on;
                    log.LogInformation("Onay anahtarı {State}", on ? "AÇIK: uzak erişim açılıyor" : "KAPALI: uzak erişim kapatılıyor");
                    if (on) await netBird.UpAsync(stoppingToken); else await netBird.DownAsync(stoppingToken);
                    last = on;
                }
                await Task.Delay(_o.PollMilliseconds, stoppingToken);
            }
        }
    }
}
