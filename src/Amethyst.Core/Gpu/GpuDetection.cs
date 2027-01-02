using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Gpu;

/// <summary>Display adapters and their drivers, read from the device registry (no WMI, no processes).</summary>
public static class GpuDetection
{
    public static List<GpuAdapter> Adapters()
    {
        var list = new List<GpuAdapter>();
        try
        {
            SystemInfoService.ForEachDisplayAdapter(key =>
            {
                var name = key.GetValue("DriverDesc") as string ?? "";
                if (name.Length == 0 || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) return;
                var device = key.GetValue("MatchingDeviceId") as string ?? "";
                var windows = key.GetValue("DriverVersion") as string ?? "";
                var vendor = VendorOf(device, name);
                var vendorVersion = vendor switch
                {
                    GpuVendor.Nvidia => SystemInfoService.NvidiaVersionFromWindows(windows),
                    // AMD's installer records the Adrenalin version it installed in the adapter's driver key.
                    GpuVendor.Amd => key.GetValue("RadeonSoftwareVersion") as string,
                    _ => null,
                };
                list.Add(new GpuAdapter(vendor, name.Trim(), windows, string.IsNullOrWhiteSpace(vendorVersion) ? null : vendorVersion.Trim(), device,
                    key.GetValue("DriverDate") as string) { InfFile = key.GetValue("InfPath") as string });
            });
        }
        catch (Exception ex) { Log.Warn("GPU detection: " + ex.Message); }
        return list;
    }

    public static GpuVendor VendorOf(string matchingDeviceId, string name)
    {
        if (matchingDeviceId.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase) || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Nvidia;
        if (matchingDeviceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase) || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("AMD ", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Amd;
        if (matchingDeviceId.Contains("VEN_8086", StringComparison.OrdinalIgnoreCase) || name.Contains("Intel", StringComparison.OrdinalIgnoreCase)) return GpuVendor.Intel;
        return GpuVendor.Other;
    }

    /// <summary>
    /// Compares driver versions part by part ("566.36" vs "572.16", "24.12.1" vs "25.1.1"). Non-numeric parts
    /// compare as 0. Returns &lt;0 when a is older.
    /// </summary>
    public static int CompareVersions(string? a, string? b)
    {
        var pa = Parts(a);
        var pb = Parts(b);
        for (var i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            var x = i < pa.Length ? pa[i] : 0;
            var y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        return 0;

        static long[] Parts(string? v) => (v ?? "").Split('.', '-', ' ').Select(p => long.TryParse(new string(p.TakeWhile(char.IsDigit).ToArray()), out var n) ? n : 0).ToArray();
    }
}
