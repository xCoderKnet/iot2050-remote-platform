using System.Globalization;
using System.Reflection;

namespace IotPlatform.Agent.Services;

/// <summary>IOT2050 sağlık bilgileri (sıcaklık, disk, çalışma süresi, seri no).</summary>
public sealed class SystemInfo
{
    public static string AgentVersion { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    public string SerialNumber()
    {
        foreach (var path in new[] { "/proc/device-tree/serial-number", "/sys/firmware/devicetree/base/serial-number", "/etc/machine-id" })
        {
            try
            {
                if (File.Exists(path))
                {
                    var s = File.ReadAllText(path).Trim('\0', ' ', '\n', '\r');
                    if (s.Length > 0) return s;
                }
            }
            catch { /* sonraki kaynağı dene */ }
        }
        return Environment.MachineName;
    }

    public double? CpuTemperatureC()
    {
        try
        {
            var raw = File.ReadAllText("/sys/class/thermal/thermal_zone0/temp").Trim();
            return double.Parse(raw, CultureInfo.InvariantCulture) / 1000.0;
        }
        catch { return null; }
    }

    public double? DiskUsedPercent()
    {
        try
        {
            var d = new DriveInfo(OperatingSystem.IsWindows() ? "C:\\" : "/");
            return 100.0 * (d.TotalSize - d.AvailableFreeSpace) / d.TotalSize;
        }
        catch { return null; }
    }

    public long UptimeSeconds() => Environment.TickCount64 / 1000;
}
