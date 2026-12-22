using System.Net;
using System.Net.Sockets;
using IotPlatform.Agent;
using IotPlatform.Agent.Plc;
using IotPlatform.Contracts;
using Microsoft.Extensions.Logging.Abstractions;
using Opc.Ua;
using Opc.Ua.Configuration;
using Opc.Ua.Server;

namespace IotPlatform.Tests;

/// <summary>OPC UA okuyucuyu bellek içi gerçek bir OPC UA sunucusuna karşı dener.</summary>
public sealed class OpcUaTests : IAsyncLifetime
{
    private const string Ns = "urn:test:cnc";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"opcua-{Guid.NewGuid():N}");
    private readonly int _port = FreePort();
    private readonly Guid _machineId = Guid.NewGuid();
    private ApplicationInstance? _server;

    public async Task InitializeAsync() => _server = await StartServerAsync("sunucu1", secure: true);

    public async Task DisposeAsync()
    {
        if (_server is not null) await _server.StopAsync();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private MachineConfig Machine => new(_machineId, "CNC", PlcProtocol.OpcUa, "127.0.0.1", _port, 0, 0, PlcCpuType.S71500, 1000, []);

    private OpcUaPlcReader Reader(Action<OpcUaMachineOptions>? set = null)
    {
        var o = new OpcUaMachineOptions { Username = "iot", Password = "test-parola" };
        set?.Invoke(o);
        var agent = new AgentOptions { DataDirectory = Path.Combine(_dir, "agent") };
        agent.OpcUa[_machineId.ToString()] = o;
        return new OpcUaPlcReader(Machine, agent, NullLoggerFactory.Instance);
    }

    private static TagConfig Tag(string name, string id) => new(name, id, TagDataType.Real);

    [Fact]
    public async Task Reads_values_over_encrypted_connection_with_user()
    {
        await using var reader = Reader();
        await reader.ConnectAsync(default);
        Assert.True(reader.IsConnected);
        var v = await reader.ReadAsync(
            [Tag("r10", "ns=2;s=/Channel/Parameter/R[u1,10]"), Tag("sayac", "ns=2;s=Sayac"), Tag("program", "ns=2;s=Program")], default);
        Assert.Equal(12.5, v["r10"]);
        Assert.Equal(42, v["sayac"]);
        Assert.Equal("PARCA_1.MPF", v["program"]);
    }

    [Fact]
    public async Task Unknown_tag_is_named_in_error()
    {
        await using var reader = Reader();
        await reader.ConnectAsync(default);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            reader.ReadAsync([Tag("sayac", "ns=2;s=Sayac"), Tag("yok", "ns=2;s=Yok")], default));
        Assert.Contains("yok: BadNodeIdUnknown", ex.Message);
        Assert.DoesNotContain("sayac", ex.Message);
    }

    [Fact]
    public async Task Wrong_password_is_rejected()
    {
        await using var reader = Reader(o => o.Password = "yanlis");
        await Assert.ThrowsAsync<ServiceResultException>(() => reader.ConnectAsync(default));
        Assert.False(reader.IsConnected);
    }

    [Fact]
    public async Task Changed_server_certificate_is_rejected()
    {
        await using (var reader = Reader()) await reader.ConnectAsync(default);
        await using (var again = Reader()) await again.ConnectAsync(default); // aynı sertifika kabul

        await _server!.StopAsync();
        _server = await StartServerAsync("sunucu2", secure: true);
        await using var changed = Reader();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => changed.ConnectAsync(default));
        Assert.Contains("sertifikası değişmiş", ex.Message);
    }

    [Fact]
    public async Task Unencrypted_server_needs_explicit_permission()
    {
        await _server!.StopAsync();
        _server = await StartServerAsync("sunucu3", secure: false);
        await using (var refused = Reader())
            await Assert.ThrowsAnyAsync<Exception>(() => refused.ConnectAsync(default));
        await using var allowed = Reader(o => { o.AllowUnsecured = true; o.Username = null; });
        await allowed.ConnectAsync(default);
        Assert.Equal(42, (await allowed.ReadAsync([Tag("sayac", "ns=2;s=Sayac")], default))["sayac"]);
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private async Task<ApplicationInstance> StartServerAsync(string name, bool secure)
    {
        var telemetry = DefaultTelemetry.Create(_ => { });
        var pki = Path.Combine(_dir, name);
        var app = new ApplicationInstance(telemetry) { ApplicationName = name, ApplicationType = ApplicationType.Server };
        var policies = app.Build($"urn:localhost:{name}", "urn:test").AsServer([$"opc.tcp://127.0.0.1:{_port}"]);
        var b = secure
            ? policies.AddPolicy(MessageSecurityMode.SignAndEncrypt, SecurityPolicies.Basic256Sha256).AddUserTokenPolicy(UserTokenType.UserName)
            : policies.AddUnsecurePolicyNone().AddUserTokenPolicy(UserTokenType.Anonymous);
        await b.AddSecurityConfiguration(ApplicationConfigurationBuilder.CreateDefaultApplicationCertificates(
                $"CN={name}", CertificateStoreType.Directory, Path.Combine(pki, "own")), pki)
            .SetAutoAcceptUntrustedCertificates(true)
            .CreateAsync();
        await app.CheckApplicationInstanceCertificatesAsync(true);
        await app.StartAsync(new TestServer());
        return app;
    }

    private sealed class TestServer : StandardServer
    {
        protected override MasterNodeManager CreateMasterNodeManager(IServerInternal server, ApplicationConfiguration configuration)
            => new(server, configuration, null, new Nodes(server, configuration));

        protected override void OnServerStarted(IServerInternal server)
        {
            base.OnServerStarted(server);
            server.SessionManager.ImpersonateUser += (_, e) =>
            {
                if (e.NewIdentity is UserNameIdentityToken u &&
                    (u.UserName != "iot" || System.Text.Encoding.UTF8.GetString(u.DecryptedPassword) != "test-parola"))
                    throw new ServiceResultException(StatusCodes.BadUserAccessDenied);
            };
        }
    }

    private sealed class Nodes(IServerInternal server, ApplicationConfiguration c) : CustomNodeManager2(server, c, Ns)
    {
        public override void CreateAddressSpace(IDictionary<NodeId, IList<IReference>> externalReferences)
        {
            Add("/Channel/Parameter/R[u1,10]", 12.5, DataTypeIds.Double);
            Add("Sayac", 42, DataTypeIds.Int32);
            Add("Program", "PARCA_1.MPF", DataTypeIds.String);
        }

        private void Add(string id, object value, NodeId type) => AddPredefinedNode(SystemContext, new BaseDataVariableState(null)
        {
            NodeId = new NodeId(id, NamespaceIndex), BrowseName = new QualifiedName(id, NamespaceIndex), DisplayName = id,
            DataType = type, ValueRank = ValueRanks.Scalar, Value = value,
            AccessLevel = AccessLevels.CurrentRead, UserAccessLevel = AccessLevels.CurrentRead
        });
    }
}
