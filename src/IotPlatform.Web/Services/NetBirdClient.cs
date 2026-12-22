using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Options;

namespace IotPlatform.Web.Services;

/// <summary>
/// NetBird yönetim API'si istemcisi (https://docs.netbird.io/api).
/// Platform; cihaz kaydı için tek kullanımlık setup key, "Bağlan" için süreli erişim politikası oluşturur.
/// </summary>
public sealed class NetBirdClient(HttpClient http, IOptions<NetBirdOptions> options, ILogger<NetBirdClient> log)
{
    private readonly NetBirdOptions _o = options.Value;
    public bool Enabled => _o.Enabled;

    private HttpRequestMessage Request(HttpMethod method, string path, object? body = null)
    {
        var req = new HttpRequestMessage(method, new Uri(new Uri(_o.ManagementUrl!.TrimEnd('/') + "/"), path.TrimStart('/')));
        req.Headers.Authorization = new AuthenticationHeaderValue("Token", _o.ApiToken);
        if (body is not null) req.Content = JsonContent.Create(body);
        return req;
    }

    private async Task<T> SendAsync<T>(HttpRequestMessage req, CancellationToken ct)
    {
        using var res = await http.SendAsync(req, ct);
        if (!res.IsSuccessStatusCode)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            log.LogWarning("NetBird API {Method} {Uri} -> {Status}: {Body}", req.Method, req.RequestUri, (int)res.StatusCode, text);
            res.EnsureSuccessStatusCode();
        }
        return (await res.Content.ReadFromJsonAsync<T>(ct))!;
    }

    /// <summary>Tek kullanımlık, süreli setup key. Cihaz bununla NetBird'e katılır.</summary>
    public async Task<string> CreateSetupKeyAsync(string name, CancellationToken ct = default)
    {
        var body = new
        {
            name,
            type = "one-off",
            expires_in = _o.SetupKeyValidityDays * 86400,
            auto_groups = string.IsNullOrEmpty(_o.DevicesGroupId) ? Array.Empty<string>() : [_o.DevicesGroupId],
            usage_limit = 1,
            ephemeral = false
        };
        var key = await SendAsync<SetupKeyDto>(Request(HttpMethod.Post, "api/setup-keys", body), ct);
        return key.Key;
    }

    public async Task<IReadOnlyList<PeerDto>> ListPeersAsync(CancellationToken ct = default)
        => await SendAsync<List<PeerDto>>(Request(HttpMethod.Get, "api/peers"), ct);

    public async Task DeletePeerAsync(string peerId, CancellationToken ct = default)
    {
        using var res = await http.SendAsync(Request(HttpMethod.Delete, $"api/peers/{peerId}"), ct);
        res.EnsureSuccessStatusCode();
    }

    public async Task<GroupDto> CreateGroupAsync(string name, IEnumerable<string> peerIds, CancellationToken ct = default)
        => await SendAsync<GroupDto>(Request(HttpMethod.Post, "api/groups", new { name, peers = peerIds.ToArray() }), ct);

    public async Task<IReadOnlyList<GroupDto>> ListGroupsAsync(CancellationToken ct = default)
        => await SendAsync<List<GroupDto>>(Request(HttpMethod.Get, "api/groups"), ct);

    /// <summary>
    /// Kaynak gruptan (teknisyen) hedef gruba (cihaz) belirli TCP portlarına izin veren politika.
    /// Makine ağına erişim, cihazın "routing peer" olduğu NetBird Network kaynağı üzerinden geçer.
    /// </summary>
    public async Task<string> CreateAccessPolicyAsync(string name, string sourceGroupId, string destinationGroupId,
        IEnumerable<string> ports, string? destinationResourceId = null, IEnumerable<string>? extraDevicePorts = null,
        CancellationToken ct = default)
    {
        var rules = new List<object>();
        rules.Add(destinationResourceId is null
            ? new
            {
                name, enabled = true, action = "accept", bidirectional = false, protocol = "tcp",
                ports = ports.ToArray(), sources = new[] { sourceGroupId }, destinations = new[] { destinationGroupId }
            }
            : new
            {
                name, enabled = true, action = "accept", bidirectional = false, protocol = "tcp",
                ports = ports.ToArray(), sources = new[] { sourceGroupId },
                destinationResource = new { id = destinationResourceId, type = "subnet" }
            });

        // Makine ağı kaynağı kullanılıyorsa cihazın kendisine (ör. SSH) ayrı kural.
        var extra = extraDevicePorts?.ToArray() ?? [];
        if (destinationResourceId is not null && extra.Length > 0)
            rules.Add(new
            {
                name = $"{name}-cihaz", enabled = true, action = "accept", bidirectional = false, protocol = "tcp",
                ports = extra, sources = new[] { sourceGroupId }, destinations = new[] { destinationGroupId }
            });

        var policy = await SendAsync<PolicyDto>(Request(HttpMethod.Post, "api/policies",
            new { name, description = "IotPlatform süreli erişim", enabled = true, rules }), ct);
        return policy.Id;
    }

    public async Task DeletePolicyAsync(string policyId, CancellationToken ct = default)
    {
        using var res = await http.SendAsync(Request(HttpMethod.Delete, $"api/policies/{policyId}"), ct);
        if (res.StatusCode != System.Net.HttpStatusCode.NotFound) res.EnsureSuccessStatusCode();
    }

    public sealed record SetupKeyDto([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("key")] string Key);
    public sealed record PeerDto(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("name")] string Name,
        [property: JsonPropertyName("hostname")] string? Hostname,
        [property: JsonPropertyName("ip")] string? Ip,
        [property: JsonPropertyName("connected")] bool Connected);
    public sealed record GroupDto([property: JsonPropertyName("id")] string Id, [property: JsonPropertyName("name")] string Name);
    public sealed record PolicyDto([property: JsonPropertyName("id")] string Id);
}
