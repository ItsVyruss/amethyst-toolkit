using System.Management;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.SystemInfo;

public sealed record GpuInfo(string Name, string DriverVersion, string? NvidiaVersion, long? MemoryBytes);

public sealed class SystemSummary
{
    public string Windows { get; init; } = "";
    public string Edition { get; init; } = "";
    public int Build { get; init; }
    public string Cpu { get; init; } = "";
    public int Cores { get; init; }
    public int Threads { get; init; }
    public long MemoryBytes { get; init; }
    public List<GpuInfo> Gpus { get; init; } = [];
    public string Motherboard { get; init; } = "";
    public string Bios { get; init; } = "";
    public string ComputerName { get; init; } = Environment.MachineName;
    public TimeSpan Uptime { get; init; }

    public string? NvidiaDriver => Gpus.FirstOrDefault(g => g.NvidiaVersion != null)?.NvidiaVersion;
}

/// <summary>A one-time snapshot of the hardware and OS through WMI. Not a monitor: nothing polls.</summary>
public static class SystemInfoService
{
    public static SystemSummary Collect()
    {
        string cpu = ""; int cores = 0, threads = 0;
        foreach (var o in Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors FROM Win32_Processor"))
        {
            cpu = (o["Name"]?.ToString() ?? "").Trim();
            cores += Convert.ToInt32(o["NumberOfCores"] ?? 0);
            threads += Convert.ToInt32(o["NumberOfLogicalProcessors"] ?? 0);
        }
        long memory = 0;
        foreach (var o in Query("SELECT Capacity FROM Win32_PhysicalMemory")) memory += Convert.ToInt64(o["Capacity"] ?? 0L);
        var gpus = Query("SELECT Name, DriverVersion, AdapterRAM, PNPDeviceID FROM Win32_VideoController")
            .Select(o =>
            {
                var name = o["Name"]?.ToString() ?? "";
                var driver = o["DriverVersion"]?.ToString() ?? "";
                var isNvidia = (o["PNPDeviceID"]?.ToString() ?? "").Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                               || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
                long? ram = o["AdapterRAM"] is { } r ? Convert.ToInt64(r) : null;
                return new GpuInfo(name, driver, isNvidia ? NvidiaVersionFromWindows(driver) : null, ram);
            })
            .Where(g => !g.Name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var board = Query("SELECT Manufacturer, Product FROM Win32_BaseBoard")
            .Select(o => $"{o["Manufacturer"]} {o["Product"]}".Trim()).FirstOrDefault() ?? "";
        var bios = Query("SELECT SMBIOSBIOSVersion, Manufacturer FROM Win32_BIOS")
            .Select(o => $"{o["Manufacturer"]} {o["SMBIOSBIOSVersion"]}".Trim()).FirstOrDefault() ?? "";

        return new SystemSummary
        {
            Windows = WindowsVersion.Summary,
            Edition = WindowsVersion.Edition,
            Build = WindowsVersion.Build,
            Cpu = cpu, Cores = cores, Threads = threads,
            MemoryBytes = memory,
            Gpus = gpus,
            Motherboard = board,
            Bios = bios,
            Uptime = TimeSpan.FromMilliseconds(Environment.TickCount64),
        };
    }

    /// <summary>Windows reports NVIDIA drivers as e.g. 32.0.15.6094; the public version is the last five digits: 560.94.</summary>
    public static string? NvidiaVersionFromWindows(string driverVersion)
    {
        var digits = new string(driverVersion.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return null;
        var last = digits[^5..];
        return $"{int.Parse(last[..3])}.{last[3..]}";
    }

    private static List<ManagementBaseObject> Query(string wql)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(wql);
            return searcher.Get().Cast<ManagementBaseObject>().ToList();
        }
        catch (Exception ex)
        {
            Log.Error("WMI query failed: " + wql, ex);
            return [];
        }
    }
}
