using System.Security.Claims;
using System.Text.Json;
using IotPlatform.Agent;
using IotPlatform.Agent.Plc;
using IotPlatform.Agent.Services;
using IotPlatform.Contracts;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using IotPlatform.Web.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using S = IotPlatform.Contracts.WorkOrderStatus;

namespace IotPlatform.Tests;

/// <summary>Panel → sunucu → gerçek agent servisi → sanal makine → sunucu.</summary>
public class WorkOrderTests(AgentApiTests.Factory factory) : IClassFixture<AgentApiTests.Factory>
{
    private static readonly ClaimsPrincipal Admin = User(Roles.SuperAdmin);
    private static ClaimsPrincipal User(string role) => new(new ClaimsIdentity(
        [new(ClaimTypes.NameIdentifier, Guid.NewGuid().ToString()), new(ClaimTypes.Name, role), new(ClaimTypes.Role, role)], "test"));

    private sealed class HttpFactory(AgentApiTests.Factory f) : IHttpClientFactory { public HttpClient CreateClient(string name) => f.CreateClient(); }

    private sealed record Rig(Guid DeviceId, Guid MachineId, WorkOrderAgentService Agent, string Dir);

    private async Task<Rig> SetupAsync(PlcProtocol protocol = PlcProtocol.Simulated, IS7DbAccess? plc = null)
    {
        SimulatedMachine.PartTime = TimeSpan.FromMilliseconds(300);
        using var scope = factory.Services.CreateScope();
        var devices = scope.ServiceProvider.GetRequiredService<DeviceService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var created = await devices.CreateAsync(Admin, "GW");
        var enroll = await devices.EnrollAsync(new(created.EnrollmentToken, "SN", "h", "0"));
        var machine = new Machine { DeviceId = created.DeviceId, Name = "Abkant", Protocol = protocol, OrdersEnabled = true };
        db.Machines.Add(machine);
        await db.SaveChangesAsync();

        var dir = Directory.CreateTempSubdirectory("agent-").FullName;
        File.WriteAllText(Path.Combine(dir, "identity.json"), JsonSerializer.Serialize(new AgentIdentity(enroll.DeviceId, enroll.ApiKey, enroll.Mqtt)));
        var options = Options.Create(new AgentOptions { DataDirectory = dir });
        var http = new HttpFactory(factory);
        var identity = new IdentityStore(options, http, null!, null!, NullLogger<IdentityStore>.Instance);
        var platform = new PlatformClient(http, identity);
        var config = new ConfigStore(options, platform, NullLogger<ConfigStore>.Instance);
        await config.RefreshAsync(default);
        return new(created.DeviceId, machine.Id, new(options, identity, platform, config, NullLogger<WorkOrderAgentService>.Instance,
            plc is null ? null : _ => new S7OrderTarget(plc)), dir);
    }

    private async Task<WorkOrder> SendAsync(Guid machineId, string no, int qty = 2, string? file = null, byte[]? content = null, ClaimsPrincipal? user = null, double length = 500)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<WorkOrderService>()
            .CreateAsync(user ?? Admin, machineId, new(no, WorkMaterial.Boru, length, qty, file, content));
    }

    private async Task CancelAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<WorkOrderService>().CancelAsync(Admin, id);
    }

    private async Task<WorkOrder> GetAsync(Guid id)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().WorkOrders.AsNoTracking().SingleAsync(o => o.Id == id);
    }

    private async Task SetAsync(Guid id, Action<WorkOrder> change)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        change(await db.WorkOrders.SingleAsync(o => o.Id == id));
        await db.SaveChangesAsync();
    }

    private async Task<WorkOrder> UntilAsync(Guid id, Func<WorkOrder, bool> done)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        while (true)
        {
            var o = await GetAsync(id);
            if (done(o)) return o;
            Assert.True(DateTime.UtcNow < end, $"Beklenen duruma gelmedi: {o.Status} {o.Message}");
            await Task.Delay(50);
        }
    }

    [Fact]
    public async Task Order_with_file_reaches_machine_and_completes_and_busy_machine_rejects()
    {
        var rig = await SetupAsync();
        await rig.Agent.StartAsync(default);
        await Task.Delay(1500); // agent uzun beklemeye geçsin: emir bekleyen isteği uyandırmalı
        var content = "G0 X0\nM30\n"u8.ToArray();
        var sent = DateTime.UtcNow;
        var first = await SendAsync(rig.MachineId, "IE-1", 8, "PARCA.MPF", content);
        await UntilAsync(first.Id, o => o.Status == S.Accepted);
        Assert.True(DateTime.UtcNow - sent < TimeSpan.FromSeconds(5), "Emir bekleyen isteği uyandırmadı");

        var second = await SendAsync(rig.MachineId, "IE-2");
        var rejected = await UntilAsync(second.Id, o => o.Status > S.Written);
        Assert.Equal(S.Rejected, rejected.Status);
        Assert.Equal("Makine çalışıyor.", rejected.Message);
        Assert.Equal(2, rejected.Sequence);

        var finished = await UntilAsync(first.Id, o => o.Status > S.Accepted || o.Status == S.Completed);
        Assert.Equal((S.Completed, 8), (finished.Status, finished.Produced));
        Assert.Equal(content, File.ReadAllBytes(Path.Combine(rig.Dir, "orders", first.Id.ToString("N"), "PARCA.MPF")));
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task Corrupt_file_is_never_written_to_machine()
    {
        var rig = await SetupAsync();
        var o = await SendAsync(rig.MachineId, "IE-1", 1, "a.dxf", [1, 2, 3]);
        await SetAsync(o.Id, x => x.FileSha256 = new string('0', 64));
        await rig.Agent.StartAsync(default);
        var r = await UntilAsync(o.Id, x => x.Status > S.Written);
        Assert.Equal(S.Failed, r.Status);
        Assert.Contains("SHA-256", r.Message);
        Assert.Equal(MachineReplyKind.None, SimulatedMachine.For(rig.MachineId).Reply(1).Kind);
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task Interrupted_order_is_not_written_twice()
    {
        var rig = await SetupAsync();
        var o = await SendAsync(rig.MachineId, "IE-1");
        await SetAsync(o.Id, x => x.Status = S.OnDevice); // agent yazma anında kapanmış
        await rig.Agent.StartAsync(default);
        var r = await UntilAsync(o.Id, x => x.Status > S.Written);
        Assert.Equal(S.Failed, r.Status);
        Assert.Equal(MachineReplyKind.None, SimulatedMachine.For(rig.MachineId).Reply(1).Kind);
        await rig.Agent.StopAsync(default);
    }

    [Theory]
    [InlineData(PlcProtocol.S7)]
    [InlineData(PlcProtocol.OpcUa)]
    public async Task Real_machines_refuse_orders(PlcProtocol protocol)
    {
        var rig = await SetupAsync(protocol);
        var o = await SendAsync(rig.MachineId, "1001");
        await rig.Agent.StartAsync(default);
        var r = await UntilAsync(o.Id, x => x.Status > S.Written);
        Assert.Equal(S.Failed, r.Status);
        Assert.Contains("cihazda açık değil", r.Message);
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task Other_device_cannot_see_or_report_order()
    {
        var a = await SetupAsync();
        var b = await SetupAsync();
        var o = await SendAsync(a.MachineId, "IE-1", 1, "a.dxf", [1]);
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<WorkOrderService>();
        Assert.Empty(await orders.OpenForDeviceAsync(b.DeviceId, TimeSpan.Zero));
        Assert.Null(await orders.FileForDeviceAsync(b.DeviceId, o.Id));
        Assert.Null(await orders.ReportAsync(b.DeviceId, o.Id, new(S.OnDevice, null, null, null)));
        Assert.Equal([1], await orders.FileForDeviceAsync(a.DeviceId, o.Id));
    }

    [Fact]
    public async Task Timeout_cancel_and_permissions()
    {
        var rig = await SetupAsync();
        using var scope = factory.Services.CreateScope();
        var orders = scope.ServiceProvider.GetRequiredService<WorkOrderService>();

        foreach (var role in new[] { Roles.CustomerOperator, Roles.CustomerAdmin }) // operatör hiç, başka firmanın yöneticisi bu makineye
            await Assert.ThrowsAsync<WorkOrderException>(() => SendAsync(rig.MachineId, "X", user: User(role)));

        var o = await SendAsync(rig.MachineId, "IE-1");
        await SetAsync(o.Id, x => { x.Status = S.Written; x.UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(-5); });
        await orders.ExpireAsync();
        Assert.Equal(S.TimedOut, (await GetAsync(o.Id)).Status);
        Assert.True(await orders.ReportAsync(rig.DeviceId, o.Id, new(S.Completed, 0, null, 2))); // geç cevap gerçeği düzeltir
        await Assert.ThrowsAsync<WorkOrderException>(() => orders.CancelAsync(Admin, o.Id));

        var p = await SendAsync(rig.MachineId, "IE-2");
        await orders.CancelAsync(Admin, p.Id);
        Assert.False(await orders.ReportAsync(rig.DeviceId, p.Id, new(S.OnDevice, null, null, null))); // iptal edilen emir makineye gidemez
    }

    [Fact]
    public async Task S7_handshake_accept_run_reject_and_complete()
    {
        var plc = new FakePlc();
        plc.AnswerOnly(41); // daha önce 41 emir cevaplanmış
        var rig = await SetupAsync(PlcProtocol.S7, plc);
        await rig.Agent.StartAsync(default);
        var a = await SendAsync(rig.MachineId, "1001", 2, "PARCA_1.dxf", [1, 2], length: 900);
        var r = await UntilAsync(a.Id, o => o.Status == S.Accepted);
        Assert.Equal("Operatörün başlatması bekleniyor.", r.Message);
        Assert.Equal((42, 1001, 900f, 2, "PARCA_1.dxf"), (plc.I32(101, 0), plc.I32(101, 4), plc.F32(101, 16), plc.I32(101, 20), plc.Text()));

        plc.Start();
        await UntilAsync(a.Id, o => o.Message == "Çalışıyor.");
        var b = await SendAsync(rig.MachineId, "1002", length: 900);
        r = await UntilAsync(b.Id, o => o.Status > S.Written);
        Assert.Equal((S.Rejected, 1), (r.Status, r.ResultCode));
        plc.Produce(1);
        await UntilAsync(a.Id, o => o.Produced == 1 && o.Status == S.Accepted); // ret, süren emri bozmaz
        plc.Produce(2);
        await UntilAsync(a.Id, o => o.Status == S.Completed && o.Produced == 2);

        var c = await SendAsync(rig.MachineId, "1003", length: 500);
        r = await UntilAsync(c.Id, o => o.Status > S.Written);
        Assert.Equal((S.Rejected, 3), (r.Status, r.ResultCode));
        await Assert.ThrowsAsync<WorkOrderException>(() => SendAsync(rig.MachineId, "1001", length: 900)); // aynı numara
        await Assert.ThrowsAsync<WorkOrderException>(() => SendAsync(rig.MachineId, "IE-1", length: 900));
        Assert.True(plc.OnlyOrderDbWritten);
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task S7_two_orders_at_once_are_both_answered_and_waiting_one_can_be_cancelled()
    {
        var plc = new FakePlc();
        var rig = await SetupAsync(PlcProtocol.S7, plc);
        var a = await SendAsync(rig.MachineId, "1", length: 900);
        var b = await SendAsync(rig.MachineId, "2", length: 900);
        await rig.Agent.StartAsync(default);
        var states = new[] { await UntilAsync(a.Id, o => o.Status is S.Accepted or S.Rejected), await UntilAsync(b.Id, o => o.Status is S.Accepted or S.Rejected) };
        Assert.Equal(6, Assert.Single(states, o => o.Status == S.Rejected).ResultCode);
        var waiting = Assert.Single(states, o => o.Status == S.Accepted);
        Assert.Equal(waiting.OrderNo, plc.I32(102, 8).ToString());

        await CancelAsync(waiting.Id);
        await UntilAsync(waiting.Id, o => o.Status == S.Cancelled);
        Assert.Equal(3, plc.I32(102, 0));

        // Çalışan emir iptal edilemez ve izlenmeye devam eder.
        var c = await SendAsync(rig.MachineId, "3", length: 900);
        await UntilAsync(c.Id, o => o.Status == S.Accepted);
        plc.Start();
        await CancelAsync(c.Id);
        var refused = await UntilAsync(c.Id, o => o.Message?.StartsWith("İptal edilemedi") == true || o.Status != S.Accepted);
        Assert.Equal((S.Accepted, false), (refused.Status, refused.CancelRequested));
        plc.Produce(2);
        await UntilAsync(c.Id, o => o.Status == S.Completed);
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task S7_stopped_plc_is_never_written()
    {
        var plc = new FakePlc { Running = false };
        var rig = await SetupAsync(PlcProtocol.S7, plc);
        var o = await SendAsync(rig.MachineId, "7", length: 900);
        await rig.Agent.StartAsync(default);
        var r = await UntilAsync(o.Id, x => x.Status > S.Written);
        Assert.Equal(S.Failed, r.Status);
        Assert.Contains("PLC programı çalışmıyor", r.Message);
        Assert.Equal(0, plc.Writes);
        await rig.Agent.StopAsync(default);
    }

    [Fact]
    public async Task S7_order_is_followed_after_agent_restart_without_second_write()
    {
        var plc = new FakePlc();
        var rig = await SetupAsync(PlcProtocol.S7, plc);
        var o = await SendAsync(rig.MachineId, "7", length: 900);
        await rig.Agent.StartAsync(default);
        await UntilAsync(o.Id, x => x.Status == S.Accepted);
        await rig.Agent.StopAsync(default);
        var writes = plc.Writes;
        await SetAsync(o.Id, x => x.Status = S.OnDevice); // sunucu "yazıldı" bildirimini alamamış
        await rig.Agent.StartAsync(default);
        await UntilAsync(o.Id, x => x.Status == S.Accepted);
        Assert.Equal(writes, plc.Writes);
        await rig.Agent.StopAsync(default);
    }

    /// <summary>BoruLazer.scl'deki "Is emri" bölümünün aynısı; DB101/DB102 düzeni DB_YAPISI.md'den.</summary>
    private sealed class FakePlc : IS7DbAccess
    {
        private readonly Lock _lock = new();
        private readonly Dictionary<int, byte[]> _db = new() { [101] = new byte[58], [102] = new byte[78] };
        private int _life;
        private bool _machineRunning;
        public bool Running { get; init; } = true;
        public int Writes { get; private set; }
        public bool OnlyOrderDbWritten { get; private set; } = true;

        public int I32(int db, int o) { lock (_lock) return System.Buffers.Binary.BinaryPrimitives.ReadInt32BigEndian(_db[db].AsSpan(o)); }
        public float F32(int db, int o) { lock (_lock) return System.Buffers.Binary.BinaryPrimitives.ReadSingleBigEndian(_db[db].AsSpan(o)); }
        public string Text() { lock (_lock) { Assert.Equal(32, _db[101][24]); return System.Text.Encoding.ASCII.GetString(_db[101], 26, _db[101][25]); } }
        private short I16(int db, int o) => System.Buffers.Binary.BinaryPrimitives.ReadInt16BigEndian(_db[db].AsSpan(o));
        private void Set(int o, int v) => System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(_db[102].AsSpan(o), v);
        private void Set16(int o, int v) => System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(_db[102].AsSpan(o), (short)v);
        public void AnswerOnly(int sequence) { lock (_lock) { Set(0, sequence); System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(_db[101], sequence); } }
        public void Start() { lock (_lock) { _machineRunning = true; Set16(24, 2); } }
        public void Produce(int n) { lock (_lock) { Set(20, n); if (n >= I32(102, 16)) { _machineRunning = false; Set16(24, 3); } } }

        private void Scan()
        {
            if (!Running) return;
            Set(74, ++_life);
            var sequence = I32(101, 0);
            if (sequence == 0 || sequence == I32(102, 0)) return;
            var boy = F32(101, 16);
            var pending = _db[102][25] == 1;
            var cancel = pending && !_machineRunning && I32(101, 4) == I32(102, 8) && I32(101, 20) == 0;
            var ret = cancel ? 0 : _machineRunning ? 1 : pending ? 6 : I16(101, 12) is < 0 or > 2 ? 2 : !(boy >= 800 && boy <= 1200) ? 3
                : I32(101, 20) is < 1 or > 10000 ? 4 : I32(101, 4) <= 0 ? 5 : 0;
            if (cancel) Set16(24, 0);
            else if (ret == 0) { Set(8, I32(101, 4)); Set(12, I32(101, 8)); Set(16, I32(101, 20)); Set(20, 0); Set16(24, 1); }
            Set16(4, ret == 0 ? 1 : 2);
            Set16(6, ret);
            Set(0, sequence);
        }

        public Task<byte[]> ReadAsync(int db, int offset, int count, CancellationToken ct)
        {
            lock (_lock) { Scan(); return Task.FromResult(_db[db].AsSpan(offset, count).ToArray()); }
        }

        public Task WriteAsync(int db, int offset, byte[] data, CancellationToken ct)
        {
            lock (_lock) { Writes++; OnlyOrderDbWritten &= db == 101; data.CopyTo(_db[db], offset); Scan(); }
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Theory]
    [InlineData("", 1, 100, null)]
    [InlineData("İŞ-1", 1, 100, null)]
    [InlineData("A", 0, 100, null)]
    [InlineData("A", 1, double.NaN, null)]
    [InlineData("A", 1, 100, "../../etc/x.nc")]
    [InlineData("A", 1, 100, "virus.exe")]
    public void Invalid_orders_are_refused(string no, int qty, double length, string? file) =>
        Assert.Throws<WorkOrderException>(() => WorkOrderService.Validate(new(no, WorkMaterial.Boru, length, qty, file, file is null ? null : [1])));
}
