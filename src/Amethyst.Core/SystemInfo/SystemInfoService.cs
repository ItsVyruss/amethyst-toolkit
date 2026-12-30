using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace Amethyst.Core.SystemInfo;

public sealed record GpuInfo(string Name, string DriverVersion, string? NvidiaVersion, long? MemoryBytes, string DriverDate = "");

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
    public TimeSpan Uptime => TimeSpan.FromMilliseconds(Environment.TickCount64);

    public string? NvidiaDriver => Gpus.FirstOrDefault(g => g.NvidiaVersion != null)?.NvidiaVersion;
}

/// <summary>
/// A one-time snapshot of the hardware and OS. Not a monitor: nothing polls. Read from the registry and a few
/// Win32 calls rather than WMI, which would load the whole WMI client into the app (slow first query, several MB
/// that stay resident) for a handful of strings. The snapshot is kept for the session: none of it changes while
/// the app runs, and it's a few hundred bytes.
/// </summary>
public static class SystemInfoService
{
    private static SystemSummary? _cached;
    private static readonly object Gate = new();

    public static SystemSummary Collect()
    {
        lock (Gate) return _cached ??= Read();
    }

    private static SystemSummary Read()
    {
        var (cores, threads) = SafeCall(ProcessorCounts, (0, Environment.ProcessorCount), "processor counts");
        return new SystemSummary
        {
            Windows = WindowsVersion.Summary,
            Edition = WindowsVersion.Edition,
            Build = WindowsVersion.Build,
            Cpu = Hardware.CpuName,
            Cores = cores, Threads = threads,
            MemoryBytes = SafeCall(InstalledMemory, 0L, "installed memory"),
            Gpus = SafeCall(DisplayAdapters, [], "display adapters"),
            Motherboard = $"{Hardware.Bios("BaseBoardManufacturer")} {Hardware.Bios("BaseBoardProduct")}".Trim(),
            Bios = $"{Hardware.Bios("BIOSVendor")} {Hardware.Bios("BIOSVersion")}".Trim(),
        };
    }

    private static T SafeCall<T>(Func<T> read, T fallback, string what)
    {
        try { return read(); }
        catch (Exception ex)
        {
            Log.Warn($"Could not read {what}: {ex.Message}");
            return fallback;
        }
    }

    /// <summary>Windows reports NVIDIA drivers as e.g. 32.0.15.6094; the public version is the last five digits: 560.94.</summary>
    public static string? NvidiaVersionFromWindows(string driverVersion)
    {
        var digits = new string(driverVersion.Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return null;
        var last = digits[^5..];
        return $"{int.Parse(last[..3])}.{last[3..]}";
    }

    // ---- Memory ----

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPhysicallyInstalledSystemMemory(out ulong totalKilobytes);

    /// <summary>Installed RAM as the firmware reports it (the same SMBIOS figure WMI's Win32_PhysicalMemory sums).</summary>
    private static long InstalledMemory() =>
        GetPhysicallyInstalledSystemMemory(out var kb) ? (long)kb * 1024 : throw new InvalidOperationException("GetPhysicallyInstalledSystemMemory failed");

    // ---- Cores and threads ----

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, IntPtr buffer, ref uint length);

    /// <summary>
    /// Physical cores and hardware threads across every processor group, from one record per core
    /// (SYSTEM_LOGICAL_PROCESSOR_INFORMATION_EX with RelationProcessorCore).
    /// </summary>
    internal static (int Cores, int Threads) ProcessorCounts()
    {
        const int RelationProcessorCore = 0;
        uint length = 0;
        GetLogicalProcessorInformationEx(RelationProcessorCore, IntPtr.Zero, ref length);
        if (length == 0) throw new InvalidOperationException("GetLogicalProcessorInformationEx returned no size");
        var buffer = Marshal.AllocHGlobal((int)length);
        try
        {
            if (!GetLogicalProcessorInformationEx(RelationProcessorCore, buffer, ref length))
                throw new InvalidOperationException("GetLogicalProcessorInformationEx failed: " + Marshal.GetLastWin32Error());
            int cores = 0, threads = 0, offset = 0;
            while (offset < length)
            {
                var record = buffer + offset;
                var size = Marshal.ReadInt32(record, 4);
                if (size <= 0) break;
                if (Marshal.ReadInt32(record, 0) == RelationProcessorCore)
                {
                    cores++;
                    // PROCESSOR_RELATIONSHIP starts at 8: Flags, EfficiencyClass, Reserved[20], GroupCount (at 30),
                    // then GROUP_AFFINITY entries of 16 bytes from 32, each starting with the 64-bit mask.
                    var groups = (ushort)Marshal.ReadInt16(record, 30);
                    for (var g = 0; g < groups; g++)
                        threads += System.Numerics.BitOperations.PopCount((ulong)Marshal.ReadInt64(record, 32 + g * 16));
                }
                offset += size;
            }
            return (cores, threads > 0 ? threads : Environment.ProcessorCount);
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    // ---- Display adapters ----

    private static readonly Guid DisplayClass = new("4d36e968-e325-11ce-bfc1-08002be10318");

    [StructLayout(LayoutKind.Sequential)]
    private struct DevInfoData
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr parent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint index, ref DevInfoData data);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern IntPtr SetupDiOpenDevRegKey(IntPtr set, ref DevInfoData data, uint scope, uint profile, uint keyType, int access);

    [DllImport("setupapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);

    /// <summary>
    /// The display adapters that are present now (like WMI's Win32_VideoController), with each one's driver key:
    /// DriverDesc, DriverVersion, MatchingDeviceId and the memory size the driver reports.
    /// </summary>
    private static List<GpuInfo> DisplayAdapters()
    {
        var list = new List<GpuInfo>();
        ForEachDisplayAdapter(key =>
        {
            var name = key.GetValue("DriverDesc") as string ?? "";
            if (name.Length == 0 || name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)) return;
            var driver = key.GetValue("DriverVersion") as string ?? "";
            var isNvidia = (key.GetValue("MatchingDeviceId") as string ?? "").Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)
                           || name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase);
            list.Add(new GpuInfo(name, driver, isNvidia ? NvidiaVersionFromWindows(driver) : null, MemorySize(key), DriverDate(key)));
        });
        return list;
    }

    /// <summary>Visits the driver key of every display adapter that is present now.</summary>
    internal static void ForEachDisplayAdapter(Action<RegistryKey> visit)
    {
        const uint DIGCF_PRESENT = 0x2, DICS_FLAG_GLOBAL = 0x1, DIREG_DRV = 0x2;
        const int KEY_READ = 0x20019;
        var invalid = new IntPtr(-1);
        var classGuid = DisplayClass;
        var set = SetupDiGetClassDevsW(ref classGuid, null, IntPtr.Zero, DIGCF_PRESENT);
        if (set == invalid) throw new InvalidOperationException("SetupDiGetClassDevs failed: " + Marshal.GetLastWin32Error());
        try
        {
            var data = new DevInfoData { cbSize = (uint)Marshal.SizeOf<DevInfoData>() };
            for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref data); i++)
            {
                var hkey = SetupDiOpenDevRegKey(set, ref data, DICS_FLAG_GLOBAL, 0, DIREG_DRV, KEY_READ);
                if (hkey == invalid) continue;
                using var handle = new SafeRegistryHandle(hkey, ownsHandle: true);
                using var key = RegistryKey.FromHandle(handle);
                visit(key);
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
    }

    /// <summary>"12-2-2026" in the driver key, always month first: 2026-12-02. Empty when it isn't there.</summary>
    internal static string DriverDate(string? text) => DateTime.TryParseExact(text, "M-d-yyyy", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var d) ? d.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture) : "";
    private static string DriverDate(RegistryKey key) => DriverDate(key.GetValue("DriverDate") as string);

    private static long? MemorySize(RegistryKey key)
    {
        switch (key.GetValue("HardwareInformation.qwMemorySize"))
        {
            case long q: return q;
            case byte[] { Length: >= 8 } b: return BitConverter.ToInt64(b, 0);
        }
        switch (key.GetValue("HardwareInformation.MemorySize"))
        {
            case int d: return (long)(uint)d;
            case byte[] { Length: >= 4 } b: return (long)BitConverter.ToUInt32(b, 0);
        }
        return null;
    }
}

/// <summary>CPU and firmware strings Windows keeps in the registry (copied from SMBIOS and CPUID at boot).</summary>
public static class Hardware
{
    private const string CpuKey = @"HARDWARE\DESCRIPTION\System\CentralProcessor\0";
    private const string BiosKey = @"HARDWARE\DESCRIPTION\System\BIOS";

    public static string CpuName => Read(CpuKey, "ProcessorNameString").Trim();

    /// <summary>"AuthenticAMD", "GenuineIntel", …</summary>
    public static string CpuVendorId => Read(CpuKey, "VendorIdentifier").Trim();

    /// <summary>Family, model and stepping, e.g. "AMD64 Family 26 Model 68 Stepping 0".</summary>
    public static string CpuIdentifier => Read(CpuKey, "Identifier").Trim();

    /// <summary>The base clock Windows measured at startup.</summary>
    public static int? CpuMhz => int.TryParse(Read(CpuKey, "~MHz"), out var mhz) && mhz > 0 ? mhz : null;

    /// <summary>Null on a PC that starts in legacy BIOS mode.</summary>
    public static bool? SecureBoot => Read(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") switch { "1" => true, "0" => false, _ => null };

    /// <summary>A value from HKLM\HARDWARE\DESCRIPTION\System\BIOS, e.g. BaseBoardProduct, BIOSVersion, BIOSReleaseDate.</summary>
    public static string Bios(string name) => Read(BiosKey, name).Trim();

    private static string Read(string key, string name)
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
            return k?.GetValue(name)?.ToString() ?? "";
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not read {key}\\{name}: {ex.Message}");
            return "";
        }
    }
}
