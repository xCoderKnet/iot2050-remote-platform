using System.Globalization;
using Microsoft.AspNetCore.DataProtection;
using System.Threading.RateLimiting;
using IotPlatform.Web.Authorization;
using IotPlatform.Web.Components;
using IotPlatform.Web.Components.Account;
using IotPlatform.Web.Data;
using IotPlatform.Web.Endpoints;
using IotPlatform.Web.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Panel Türkçe: tarih/sayı biçimi tr-TR. Saat dilimi konteynerde TZ ile verilir (ör. Europe/Istanbul).
var culture = CultureInfo.GetCultureInfo(builder.Configuration["Platform:Culture"] ?? "tr-TR");
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

builder.Services.AddRazorComponents().AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.AddAuthorizationBuilder()
    .AddPolicy(Policies.ManagePlatform, p => p.RequireRole(Roles.SuperAdmin))
    .AddPolicy(Policies.ManageDevices, p => p.RequireRole(Roles.SuperAdmin, Roles.Technician))
    .AddPolicy(Policies.ManageUsers, p => p.RequireRole(Roles.SuperAdmin, Roles.CustomerAdmin))
    .AddPolicy(Policies.RemoteAccess, p => p.RequireRole(Roles.SuperAdmin, Roles.Technician, Roles.CustomerAdmin))
    .AddPolicy(Policies.ViewAudit, p => p.RequireRole(Roles.SuperAdmin, Roles.Technician, Roles.CustomerAdmin));

// Veritabanı: geliştirmede SQLite (otomatik oluşur), üretimde PostgreSQL (migration ile).
var provider = builder.Configuration["Database:Provider"] ?? "Sqlite";
var isSqlite = provider.Equals("Sqlite", StringComparison.OrdinalIgnoreCase);
var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
                       ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection bulunamadı.");
builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    if (isSqlite) options.UseSqlite(connectionString);
    else options.UseNpgsql(connectionString);
});
builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        // Kullanıcıları admin oluşturur; e-posta onayı yok, kayıt (register) kapalı.
        options.SignIn.RequireConfirmedAccount = false;
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
        options.Password.RequiredLength = 10;
        options.Lockout.MaxFailedAccessAttempts = 5;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddDefaultTokenProviders();

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

// Platform servisleri
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<PlatformOptions>(builder.Configuration.GetSection(PlatformOptions.Section));
builder.Services.Configure<MqttIngestOptions>(builder.Configuration.GetSection(MqttIngestOptions.Section));
builder.Services.Configure<NetBirdOptions>(builder.Configuration.GetSection(NetBirdOptions.Section));
builder.Services.AddHttpClient<NetBirdClient>(c => c.Timeout = TimeSpan.FromSeconds(20));
builder.Services.AddScoped<AccessScope>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<DeviceService>();
builder.Services.AddScoped<RemoteAccessService>();
builder.Services.AddScoped<WorkOrderService>();
builder.Services.AddSingleton<WorkOrderNotifier>();
builder.Services.AddSingleton<TelemetryNotifier>();
builder.Services.AddSingleton<LiveTelemetry>();
builder.Services.AddSingleton<TelemetryStore>();
builder.Services.AddHostedService<MqttIngestionService>();
builder.Services.AddHostedService<RemoteSessionExpiryService>();
builder.Services.AddHostedService<WorkOrderTimeoutService>();

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.AddPolicy("agent-enroll", ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.Connection.RemoteIpAddress?.ToString() ?? "?",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
});

// Traefik/ters proxy arkasında gerçek istemci IP'si ve https
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownIPNetworks.Clear();
    o.KnownProxies.Clear();
});

// Üretimde (konteyner) oturum ve 2FA anahtarları yeniden başlatmada kaybolmasın.
var dataProtectionKeysPath = builder.Configuration["DataProtection:KeysPath"];
if (!string.IsNullOrWhiteSpace(dataProtectionKeysPath))
{
    builder.Services.AddDataProtection()
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeysPath))
        .SetApplicationName("IotPlatform");
}

var app = builder.Build();

app.UseForwardedHeaders();
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapAdditionalIdentityEndpoints();
app.MapAgentEndpoints();
app.MapMqttAuthEndpoints();
app.MapModel3DEndpoints();

await DataSeeder.SeedAsync(app.Services, app.Configuration, isSqlite);

app.Run();

public partial class Program;
