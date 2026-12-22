using IotPlatform.Agent;
using IotPlatform.Agent.Services;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);

// IOT2050'de ayar dosyası: /etc/iot-agent/appsettings.json
builder.Configuration.AddJsonFile("/etc/iot-agent/appsettings.json", optional: true, reloadOnChange: false);
builder.Services.AddSystemd();
builder.Services.Configure<AgentOptions>(builder.Configuration.GetSection(AgentOptions.Section));

builder.Services.AddHttpClient("platform", (sp, http) =>
    {
        var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
        http.BaseAddress = new Uri(o.PlatformUrl.TrimEnd('/') + "/");
        http.Timeout = TimeSpan.FromSeconds(20);
    })
    .ConfigurePrimaryHttpMessageHandler(sp =>
    {
        var o = sp.GetRequiredService<IOptions<AgentOptions>>().Value;
        var handler = new HttpClientHandler();
        if (o.AllowInvalidCertificates)
            handler.ServerCertificateCustomValidationCallback = HttpClientHandler.DangerousAcceptAnyServerCertificateValidator;
        return handler;
    });

builder.Services.AddSingleton<SystemInfo>();
builder.Services.AddSingleton<NetBirdControl>();
builder.Services.AddSingleton<IdentityStore>();
builder.Services.AddSingleton<PlatformClient>();
builder.Services.AddSingleton<ConfigStore>();
builder.Services.AddSingleton<Outbox>();

builder.Services.AddSingleton<PollingService>();
builder.Services.AddSingleton<ApprovalSwitchService>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<ApprovalSwitchService>());
builder.Services.AddHostedService(sp => sp.GetRequiredService<PollingService>());
builder.Services.AddHostedService<MqttPublisherService>();
builder.Services.AddHostedService<HeartbeatService>();
builder.Services.AddHostedService<WorkOrderAgentService>();

var host = builder.Build();
var log = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("IotAgent");
log.LogInformation("IoT Agent {Version} başlıyor. Platform: {Url}", SystemInfo.AgentVersion,
    host.Services.GetRequiredService<IOptions<AgentOptions>>().Value.PlatformUrl);
host.Run();
