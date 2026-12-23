using System.Net;
using System.Text.RegularExpressions;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Data;
using IotPlatform.Web.Services;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace IotPlatform.Tests;

public class MachineModelTests
{
    private static readonly MachineModel Tube = MachineModels.Find("boru-lazer")!;

    [Fact]
    public void Numbered_panel_tags_are_matched()
    {
        string[] tags = ["01 X_Pos", "02 Y_Pos", "03 Z_Pos", "05 X_Vel", "11 AxisValid", "17 ReadCount", "18 A_Pos", "20 A_Valid", "21 T_Valid",
            "22 ChanState", "23 R90 Adim", "24 R91 Malzeme", "25 R92 Kesilen", "26 R93 Cikacak", "27 R94 ParcaBoyu", "28 R95 KalanBoy",
            "29 R96 LazerAcik", "30 R97 AynaSikili", "31 R98 ToplamKesilen", "32 R99 ToplamHamBoru"];
        var map = MachineModels.Resolve(Tube, tags);
        Assert.Equal("01 X_Pos", map["x"]);
        Assert.Equal("18 A_Pos", map["a"]);
        Assert.Equal("23 R90 Adim", map["step"]);
        Assert.Equal("17 ReadCount", map["counter"]);
        Assert.Equal(Tube.Signals.Count, map.Count);
        Assert.Empty(MachineModels.Missing(Tube, tags));
    }

    [Fact]
    public void Plain_names_match_and_only_required_ones_are_reported_missing()
    {
        Assert.Equal(["x", "step"], MachineModels.Resolve(Tube, ["x_pos", "R90"]).Keys);
        var missing = MachineModels.Missing(Tube, ["x_pos", "R90"]).Select(s => s.Tag).ToList();
        Assert.Contains("R95", missing);
        Assert.DoesNotContain("X_Pos", missing);
        Assert.DoesNotContain("ReadCount", missing);
    }
}

public class LiveTelemetryTests
{
    [Fact]
    public void Older_packet_does_not_rewind_and_disposed_listener_is_silent()
    {
        var live = new LiveTelemetry(NullLogger<LiveTelemetry>.Instance);
        static Dictionary<string, object?> X(double v) => new() { ["X"] = v, ["metin"] = "abc" };
        var machine = Guid.NewGuid();
        var seen = new List<double>();
        var subscription = live.Subscribe(machine, s => seen.Add(s.Values["X"]));
        live.Publish(machine, 2000, X(2), DateTimeOffset.UtcNow);
        live.Publish(machine, 1000, X(1), DateTimeOffset.UtcNow);
        live.Publish(Guid.NewGuid(), 3000, X(9), DateTimeOffset.UtcNow);
        subscription.Dispose();
        live.Publish(machine, 3000, X(3), DateTimeOffset.UtcNow);

        Assert.Equal([2], seen);
        Assert.Equal(3, live.Last(machine)!.Values["X"]);
        Assert.False(live.Last(machine)!.Values.ContainsKey("metin"));
    }
}

/// <summary>Çok kiracılı ayrım: 3D model dosyasını yalnızca makineyi görebilen kullanıcı indirebilir.</summary>
public class Model3DEndpointTests(AgentApiTests.Factory factory) : IClassFixture<AgentApiTests.Factory>
{
    private const string Password = "Deneme12345!";

    [Fact]
    public async Task Model_is_served_only_to_users_who_can_see_the_machine()
    {
        Guid machineId;
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var owner = new Customer { Name = "Sahip" };
            var other = new Customer { Name = "Başkası" };
            var machine = new Machine
            {
                Name = "Boru lazer",
                Device = new Device { Name = "GW", Site = new Site { Name = "Fabrika", Customer = owner } },
                Template = new MachineTemplate { Name = "3D", Model3D = "boru-lazer" }
            };
            db.AddRange(owner, other, machine);
            await db.SaveChangesAsync();
            machineId = machine.Id;

            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            foreach (var (mail, customer) in new[] { ("sahip@test.local", owner), ("baska@test.local", other) })
            {
                var user = new ApplicationUser { UserName = mail, Email = mail, EmailConfirmed = true, CustomerId = customer.Id };
                Assert.True((await users.CreateAsync(user, Password)).Succeeded);
                await users.AddToRoleAsync(user, Roles.CustomerOperator);
            }
        }

        var url = $"/api/3d/{machineId}";
        Assert.NotEqual(HttpStatusCode.OK, (await Client().GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await (await LoginAsync("baska@test.local")).GetAsync(url)).StatusCode);

        var ok = await (await LoginAsync("sahip@test.local")).GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("glTF"u8.ToArray(), (await ok.Content.ReadAsByteArrayAsync())[..4]);
    }

    private HttpClient Client() => factory.CreateClient(new() { AllowAutoRedirect = false, BaseAddress = new("https://localhost") });

    private async Task<HttpClient> LoginAsync(string mail)
    {
        var http = Client();
        var page = await http.GetStringAsync("/Account/Login");
        var form = Regex.Matches(page, "<input[^>]*type=\"hidden\"[^>]*>").Select(m => m.Value)
            .Select(i => (Name: Regex.Match(i, "name=\"([^\"]*)\"").Groups[1].Value, Value: Regex.Match(i, "value=\"([^\"]*)\"").Groups[1].Value))
            .Where(x => x.Name is "_handler" or "__RequestVerificationToken")
            .DistinctBy(x => x.Name).ToDictionary(x => x.Name, x => x.Value);
        form["Input.Email"] = mail;
        form["Input.Password"] = Password;
        var response = await http.PostAsync("/Account/Login", new FormUrlEncodedContent(form));
        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        return http;
    }
}
