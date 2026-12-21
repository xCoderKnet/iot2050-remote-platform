using System.Net.Http.Json;
using System.Text.Json;
using IotPlatform.Contracts;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

public sealed record AgentIdentity(Guid DeviceId, string ApiKey, MqttSettings Mqtt);

/// <summary>Cihaz kimliği: ilk açılışta platforma kaydolur, sonra diskte saklar.</summary>
public sealed class IdentityStore(
    IOptions<AgentOptions> options,
    IHttpClientFactory httpFactory,
    NetBirdControl netBird,
    SystemInfo system,
    ILogger<IdentityStore> log)
{
    private readonly AgentOptions _o = options.Value;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private AgentIdentity? _identity;
    private string FilePath => Path.Combine(_o.DataDirectory, "identity.json");

    public AgentIdentity? Current => _identity;

    /// <summary>Kimlik hazır olana kadar bekler (kayıt başarısızsa 30 sn arayla yeniden dener).</summary>
    public async Task<AgentIdentity> GetAsync(CancellationToken ct)
    {
        while (true)
        {
            await _lock.WaitAsync(ct);
            try
            {
                if (_identity is not null) return _identity;
                if (File.Exists(FilePath))
                {
                    _identity = JsonSerializer.Deserialize<AgentIdentity>(await File.ReadAllTextAsync(FilePath, ct));
                    if (_identity is not null) return _identity;
                }
                _identity = await EnrollAsync(ct);
                if (_identity is not null) return _identity;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                log.LogError("Kayıt başarısız: {Message}", ex.Message);
            }
            finally { _lock.Release(); }
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        }
    }

    private async Task<AgentIdentity?> EnrollAsync(CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_o.EnrollmentToken))
        {
            log.LogError("Cihaz kayıtlı değil ve Agent:EnrollmentToken boş. Panelden kayıt anahtarı alın.");
            return null;
        }
        log.LogInformation("Platforma kaydolunuyor: {Url}", _o.PlatformUrl);
        var http = httpFactory.CreateClient("platform");
        var res = await http.PostAsJsonAsync(AgentApi.EnrollPath,
            new EnrollRequest(_o.EnrollmentToken, system.SerialNumber(), Environment.MachineName, SystemInfo.AgentVersion), ct);
        if (!res.IsSuccessStatusCode)
        {
            log.LogError("Kayıt reddedildi ({Status}): {Body}", (int)res.StatusCode, await res.Content.ReadAsStringAsync(ct));
            return null;
        }
        var enroll = (await res.Content.ReadFromJsonAsync<EnrollResponse>(ct))!;
        var identity = new AgentIdentity(enroll.DeviceId, enroll.ApiKey, enroll.Mqtt);

        Directory.CreateDirectory(_o.DataDirectory);
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(identity), ct);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(FilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        log.LogInformation("Kayıt tamam. Cihaz kimliği: {Id}", identity.DeviceId);

        if (enroll.NetBird is { } nb)
            await netBird.JoinAsync(nb.ManagementUrl, nb.SetupKey, nb.Hostname, ct);
        return identity;
    }
}
