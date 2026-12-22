using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using IotPlatform.Contracts;
using Opc.Ua;
using Opc.Ua.Client;
using Opc.Ua.Configuration;

namespace IotPlatform.Agent.Plc;

/// <summary>
/// OPC UA okuyucu (SINUMERIK ONE, S7-1500 ve diğer sunucular; varsayılan port 4840). Sadece okur.
/// Tag adresi NodeId metnidir, ör. ns=2;s=/Channel/Parameter/R[u1,10].
/// Sunucu sertifikası ilk bağlantıda kaydedilir; sonradan değişirse bağlantı reddedilir.
/// </summary>
public sealed class OpcUaPlcReader(MachineConfig machine, AgentOptions options, ILoggerFactory loggers) : IPlcReader
{
    private readonly OpcUaMachineOptions _o = options.OpcUa.GetValueOrDefault(machine.MachineId.ToString()) ?? new();
    private readonly string _dir = Path.Combine(options.DataDirectory, "opcua");
    private readonly ITelemetryContext _telemetry = new OpcTelemetry(loggers);
    private ISession? _session;

    public bool IsConnected => _session is { Connected: true, KeepAliveStopped: false };

    public async Task ConnectAsync(CancellationToken ct)
    {
        await CloseAsync();
        var config = await BuildConfigAsync(ct);
        var url = $"opc.tcp://{machine.Address}:{machine.Port}";
        var endpoint = await CoreClientUtils.SelectEndpointAsync(config, url, !_o.AllowUnsecured, 10_000, _telemetry, ct)
                       ?? throw new InvalidOperationException("OPC UA sunucusu uygun bir uç nokta vermedi.");
        var secured = endpoint.SecurityMode != MessageSecurityMode.None;
        if (!secured && !_o.AllowUnsecured)
            throw new InvalidOperationException("OPC UA sunucusu şifreli bağlantı sunmuyor. Sunucuda Basic256Sha256 açılmalı.");

        var pinFile = Path.Combine(_dir, "sunucular", $"{machine.MachineId:N}.txt");
        string? thumbprint = null;
        if (secured)
        {
            using var cert = X509CertificateLoader.LoadCertificate(endpoint.ServerCertificate);
            thumbprint = cert.GetCertHashString(HashAlgorithmName.SHA256);
            if (File.Exists(pinFile) && (await File.ReadAllTextAsync(pinFile, ct)).Trim() != thumbprint)
                throw new InvalidOperationException(
                    $"OPC UA sunucu sertifikası değişmiş. Bu bekleniyorsa cihazda {pinFile} dosyasını silin.");
        }
        config.CertificateValidator.CertificateValidation += (_, e) =>
            e.Accept = e.Certificate.GetCertHashString(HashAlgorithmName.SHA256) == thumbprint;

        var identity = string.IsNullOrEmpty(_o.Username)
            ? new UserIdentity()
            : new UserIdentity(_o.Username, System.Text.Encoding.UTF8.GetBytes(_o.Password ?? ""));
        _session = await new DefaultSessionFactory(_telemetry).CreateAsync(config,
            new ConfiguredEndpoint(null, endpoint, EndpointConfiguration.Create(config)),
            false, false, $"iot-agent {machine.Name}", 60_000, identity, null, ct);

        if (thumbprint is not null && !File.Exists(pinFile))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(pinFile)!);
            await File.WriteAllTextAsync(pinFile, thumbprint, ct);
        }
    }

    public async Task<Dictionary<string, object?>> ReadAsync(IReadOnlyList<TagConfig> tags, CancellationToken ct)
    {
        if (_session is null) throw new InvalidOperationException("OPC UA bağlı değil.");
        var nodes = new ReadValueIdCollection(tags.Select(t => new ReadValueId
        {
            NodeId = ParseNodeId(t),
            AttributeId = Attributes.Value
        }));
        var response = await _session.ReadAsync(null, 0, TimestampsToReturn.Neither, nodes, ct);

        var result = new Dictionary<string, object?>(tags.Count);
        var errors = new List<string>();
        for (var i = 0; i < tags.Count; i++)
        {
            var v = response.Results[i];
            if (StatusCode.IsBad(v.StatusCode)) errors.Add($"{tags[i].Name}: {v.StatusCode.SymbolicId}");
            else result[tags[i].Name] = Convert(v.Value);
        }
        if (errors.Count > 0) throw new InvalidOperationException($"Okunamayan tag: {string.Join(", ", errors)}");
        return result;
    }

    private static NodeId ParseNodeId(TagConfig tag)
    {
        try { return NodeId.Parse(tag.Address); }
        catch (Exception ex) when (ex is ServiceResultException or ArgumentException or FormatException)
        {
            throw new FormatException($"{tag.Name}: geçersiz OPC UA adresi '{tag.Address}' (ör. ns=2;s=/Channel/Parameter/R[u1,10]).");
        }
    }

    /// <summary>JSON'a yazılabilir değer. NaN ve sonsuz JSON'da olmadığı için null olur.</summary>
    public static object? Convert(object? value) => value switch
    {
        null => null,
        float f => float.IsFinite(f) ? Math.Round(f, 4) : null,
        double d => double.IsFinite(d) ? Math.Round(d, 6) : null,
        bool or byte or sbyte or short or ushort or int or uint or long or ulong or string => value,
        DateTime t => t.ToString("O"),
        LocalizedText t => t.Text,
        Array a and not byte[] => a.Cast<object?>().Select(Convert).ToArray(),
        _ => value.ToString()
    };

    private async Task<ApplicationConfiguration> BuildConfigAsync(CancellationToken ct)
    {
        // Özel anahtar burada durur: klasörü sadece agent kullanıcısı okusun.
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(_dir);
        else Directory.CreateDirectory(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var pki = Path.Combine(_dir, "pki");
        var app = new ApplicationInstance(_telemetry) { ApplicationName = "iot-agent", ApplicationType = ApplicationType.Client };
        var config = await app.Build($"urn:{System.Net.Dns.GetHostName()}:iot-agent", "urn:iot-agent")
            .SetOperationTimeout(10_000)
            .AsClient()
            .AddSecurityConfiguration(
                ApplicationConfigurationBuilder.CreateDefaultApplicationCertificates("CN=iot-agent", CertificateStoreType.Directory, Path.Combine(pki, "own")), pki)
            .CreateAsync(ct);
        if (!await app.CheckApplicationInstanceCertificatesAsync(true, null, ct))
            throw new InvalidOperationException("OPC UA istemci sertifikası oluşturulamadı.");
        return config;
    }

    private async Task CloseAsync()
    {
        if (_session is not { } s) return;
        _session = null;
        try { await s.CloseAsync(2000, true, CancellationToken.None); } catch { /* bağlantı zaten kopmuş olabilir */ }
        s.Dispose();
    }

    public async ValueTask DisposeAsync() => await CloseAsync();

    private sealed class OpcTelemetry(ILoggerFactory loggers) : TelemetryContextBase(loggers);
}
