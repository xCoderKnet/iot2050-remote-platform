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

    private async Task<Rig> SetupAsync(PlcProtocol protocol = PlcProtocol.Simulated)
    {
        SimulatedMachine.PartTime = TimeSpan.FromMilliseconds(300);
        using var scope = factory.Services.CreateScope();
        var devices = scope.ServiceProvider.GetRequiredService<DeviceService>();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var created = await devices.CreateAsync(Admin, "GW");
        var enroll = await devices.EnrollAsync(new(created.EnrollmentToken, "SN", "h", "0"));
        var machine = new Machine { DeviceId = created.DeviceId, Name = "Abkant", Protocol = protocol };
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
        return new(created.DeviceId, machine.Id, new(options, identity, platform, config, NullLogger<WorkOrderAgentService>.Instance), dir);
    }

    private async Task<WorkOrder> SendAsync(Guid machineId, string no, int qty = 2, string? file = null, byte[]? content = null, ClaimsPrincipal? user = null)
    {
        using var scope = factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<WorkOrderService>()
            .CreateAsync(user ?? Admin, machineId, new(no, WorkMaterial.Boru, 500, qty, file, content));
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
        Assert.Equal(MachineReplyKind.None, SimulatedMachine.For(rig.MachineId).Reply(o.Sequence).Kind);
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
        Assert.Equal(MachineReplyKind.None, SimulatedMachine.For(rig.MachineId).Reply(o.Sequence).Kind);
        await rig.Agent.StopAsync(default);
    }

    [Theory]
    [InlineData(PlcProtocol.S7)]
    [InlineData(PlcProtocol.OpcUa)]
    public async Task Real_machines_refuse_orders(PlcProtocol protocol)
    {
        var rig = await SetupAsync(protocol);
        var o = await SendAsync(rig.MachineId, "IE-1");
        await rig.Agent.StartAsync(default);
        var r = await UntilAsync(o.Id, x => x.Status > S.Written);
        Assert.Equal(S.Failed, r.Status);
        Assert.Contains("henüz açık değil", r.Message);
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
