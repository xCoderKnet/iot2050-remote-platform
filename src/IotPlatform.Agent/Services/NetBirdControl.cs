using System.Diagnostics;
using System.Net.NetworkInformation;
using Microsoft.Extensions.Options;

namespace IotPlatform.Agent.Services;

/// <summary>NetBird istemcisini komut satırından yönetir (tünel aç/kapat, ağa katıl).</summary>
public sealed class NetBirdControl(IOptions<AgentOptions> options, ILogger<NetBirdControl> log)
{
    private readonly string _cmd = options.Value.NetBirdCommand;

    public Task<bool> JoinAsync(string managementUrl, string setupKey, string hostname, CancellationToken ct) =>
        RunAsync(["up", "--management-url", managementUrl, "--setup-key", setupKey, "--hostname", hostname], ct, secret: setupKey);

    public Task<bool> UpAsync(CancellationToken ct) => RunAsync(["up"], ct);
    public Task<bool> DownAsync(CancellationToken ct) => RunAsync(["down"], ct);

    /// <summary>NetBird arayüzü (wt0) ayakta mı?</summary>
    public static bool IsTunnelUp() =>
        NetworkInterface.GetAllNetworkInterfaces().Any(n =>
            n.Name.StartsWith("wt", StringComparison.Ordinal) && n.OperationalStatus is OperationalStatus.Up or OperationalStatus.Unknown);

    private async Task<bool> RunAsync(string[] args, CancellationToken ct, string? secret = null)
    {
        var shown = string.Join(' ', args).Replace(secret ?? "\0", "***");
        try
        {
            var psi = new ProcessStartInfo(_cmd) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!;
            var stderr = p.StandardError.ReadToEndAsync(ct);
            await p.WaitForExitAsync(ct);
            if (p.ExitCode == 0) { log.LogInformation("netbird {Args} tamam", shown); return true; }
            log.LogWarning("netbird {Args} hata {Code}: {Err}", shown, p.ExitCode, await stderr);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning("netbird çalıştırılamadı ({Args}): {Message}", shown, ex.Message);
        }
        return false;
    }
}
