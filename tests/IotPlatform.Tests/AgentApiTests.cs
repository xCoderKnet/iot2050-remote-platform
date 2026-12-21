using System.Net;
using System.Net.Http.Json;
using IotPlatform.Contracts;
using IotPlatform.Web.Data;
using IotPlatform.Web.Services;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace IotPlatform.Tests;

/// <summary>Uçtan uca: panelde cihaz oluştur → agent kaydolur → kalp atışı → ayar çeker → telemetri kaydedilir.</summary>
public class AgentApiTests : IClassFixture<AgentApiTests.Factory>
{
    public sealed class Factory : WebApplicationFactory<Program>
    {
        private readonly string _db = Path.Combine(Path.GetTempPath(), $"iotplatform-test-{Guid.NewGuid():N}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:DefaultConnection", $"DataSource={_db}");
            builder.UseSetting("Database:Provider", "Sqlite");
        }
    }

    private readonly Factory _factory;
    public AgentApiTests(Factory factory) => _factory = factory;

    [Fact]
    public async Task Full_device_lifecycle()
    {
        Guid deviceId, machineId;
        string token;
        using (var scope = _factory.Services.CreateScope())
        {
            var devices = scope.ServiceProvider.GetRequiredService<DeviceService>();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var created = await devices.CreateAsync(new(), "GW-TEST-001");
            deviceId = created.DeviceId;
            token = created.EnrollmentToken;

            var template = new MachineTemplate
            {
                Name = "Test şablon",
                Tags = [new TemplateTag { Name = "sicaklik", Address = "DB1.DBD0", DataType = TagDataType.Real }]
            };
            db.MachineTemplates.Add(template);
            var machine = new Machine { DeviceId = deviceId, Name = "Pres 1", Template = template, Address = "192.168.0.10" };
            db.Machines.Add(machine);
            await db.SaveChangesAsync();
            machineId = machine.Id;
        }

        var http = _factory.CreateClient();

        // Yanlış anahtar reddedilir
        var bad = await http.PostAsJsonAsync(AgentApi.EnrollPath, new EnrollRequest("yanlis", "SN1", "iot2050", "0.1.0"));
        Assert.Equal(HttpStatusCode.Forbidden, bad.StatusCode);

        // Kayıt
        var res = await http.PostAsJsonAsync(AgentApi.EnrollPath, new EnrollRequest(token, "SN1", "iot2050", "0.1.0"));
        res.EnsureSuccessStatusCode();
        var enroll = (await res.Content.ReadFromJsonAsync<EnrollResponse>())!;
        Assert.Equal(deviceId, enroll.DeviceId);
        Assert.Equal(DeviceService.MqttUsername(deviceId), enroll.Mqtt.Username);

        // Anahtar tek kullanımlık
        var again = await http.PostAsJsonAsync(AgentApi.EnrollPath, new EnrollRequest(token, "SN1", "iot2050", "0.1.0"));
        Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);

        // Kimliksiz istek reddedilir
        Assert.Equal(HttpStatusCode.Unauthorized, (await http.GetAsync(AgentApi.ConfigPath)).StatusCode);

        http.DefaultRequestHeaders.Add(AgentApi.DeviceIdHeader, deviceId.ToString());
        http.DefaultRequestHeaders.Add(AgentApi.ApiKeyHeader, enroll.ApiKey);

        var hb = await http.PostAsJsonAsync(AgentApi.HeartbeatPath, new HeartbeatRequest(
            "0.1.0", true, true, 45.2, 30, 100, 0, [new MachineConnectionStatus(machineId, true, null)]));
        hb.EnsureSuccessStatusCode();

        var cfg = (await http.GetFromJsonAsync<AgentConfig>(AgentApi.ConfigPath))!;
        var m = Assert.Single(cfg.Machines);
        Assert.Equal("192.168.0.10", m.Address);
        Assert.Equal("DB1.DBD0", Assert.Single(m.Tags).Address);

        // Telemetri işlenir ve son değer kaydedilir
        var store = _factory.Services.GetRequiredService<TelemetryStore>();
        await store.HandleAsync(AgentApi.TelemetryTopic(deviceId, machineId), "{\"ts\":1766300000000,\"values\":{\"sicaklik\":23.5}}");

        using var check = _factory.Services.CreateScope();
        var db2 = check.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var device = await db2.Devices.FindAsync(deviceId);
        Assert.True(device!.IsOnline(DateTimeOffset.UtcNow));
        Assert.True(device.ApprovalSwitchOn);
        var latest = db2.TagLatestValues.Single(v => v.MachineId == machineId);
        Assert.Equal("23.5", latest.ValueJson);
    }
}
