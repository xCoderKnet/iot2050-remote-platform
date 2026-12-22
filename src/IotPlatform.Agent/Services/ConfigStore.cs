using System.Net.Http.Json;
using System.Text.Json;
using IotPlatform.Contracts;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>Platformdan çekilen çalışma ayarı. İnternet yokken son ayar diskten yüklenir.</summary>
public sealed class ConfigStore(IOptions<AgentOptions> options, PlatformClient platform, ILogger<ConfigStore> log)
{
    private string FilePath => Path.Combine(options.Value.DataDirectory, "config.json");
    private AgentConfig _current = new(0, []);

    public AgentConfig Current => _current;
    public event Action<AgentConfig>? Changed;

    public void LoadCached()
    {
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<AgentConfig>(File.ReadAllText(FilePath)) is { } cfg)
            {
                _current = cfg;
                log.LogInformation("Kayıtlı ayar yüklendi (sürüm {Version}, {Count} makine).", cfg.Version, cfg.Machines.Count);
                Changed?.Invoke(cfg);
            }
        }
        catch (Exception ex) { log.LogWarning("Kayıtlı ayar okunamadı: {Message}", ex.Message); }
    }

    public async Task RefreshAsync(CancellationToken ct)
    {
        var cfg = await platform.GetConfigAsync(ct);
        if (cfg is null) return;
        Directory.CreateDirectory(options.Value.DataDirectory);
        await File.WriteAllTextAsync(FilePath, JsonSerializer.Serialize(cfg), ct);
        _current = cfg;
        log.LogInformation("Yeni ayar alındı (sürüm {Version}, {Count} makine).", cfg.Version, cfg.Machines.Count);
        Changed?.Invoke(cfg);
    }
}

/// <summary>Platform HTTP istemcisi (cihaz kimliği başlıklarıyla).</summary>
public sealed class PlatformClient(IHttpClientFactory httpFactory, IdentityStore identity)
{
    private async Task<HttpClient> ClientAsync(CancellationToken ct)
    {
        var id = await identity.GetAsync(ct);
        var http = httpFactory.CreateClient("platform");
        http.DefaultRequestHeaders.Add(AgentApi.DeviceIdHeader, id.DeviceId.ToString());
        http.DefaultRequestHeaders.Add(AgentApi.ApiKeyHeader, id.ApiKey);
        return http;
    }

    public async Task<HeartbeatResponse?> HeartbeatAsync(HeartbeatRequest hb, CancellationToken ct)
    {
        var res = await (await ClientAsync(ct)).PostAsJsonAsync(AgentApi.HeartbeatPath, hb, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<HeartbeatResponse>(ct);
    }

    public async Task<AgentConfig?> GetConfigAsync(CancellationToken ct) =>
        await (await ClientAsync(ct)).GetFromJsonAsync<AgentConfig>(AgentApi.ConfigPath, ct);

    /// <summary>Bitmemiş iş emirleri. Yeni emir yoksa sunucu en fazla waitSeconds bekletir.</summary>
    public async Task<List<WorkOrderDto>> GetOrdersAsync(int waitSeconds, CancellationToken ct) =>
        await (await ClientAsync(ct)).GetFromJsonAsync<List<WorkOrderDto>>($"{AgentApi.OrdersPath}?wait={waitSeconds}", ct) ?? [];

    public async Task<byte[]> GetOrderFileAsync(Guid orderId, CancellationToken ct) =>
        await (await ClientAsync(ct)).GetByteArrayAsync($"{AgentApi.OrdersPath}/{orderId}/file", ct);

    /// <summary>false: sunucu bu geçişi kabul etmiyor (ör. emir iptal edilmiş).</summary>
    public async Task<bool> ReportOrderAsync(Guid orderId, WorkOrderStatusUpdate update, CancellationToken ct)
    {
        var res = await (await ClientAsync(ct)).PostAsJsonAsync($"{AgentApi.OrdersPath}/{orderId}/status", update, ct);
        if (res.StatusCode is System.Net.HttpStatusCode.Conflict or System.Net.HttpStatusCode.NotFound) return false;
        res.EnsureSuccessStatusCode();
        return true;
    }
}
