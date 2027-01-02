using System.Runtime.InteropServices;
using System.Text;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Benchmark;

public sealed record SensorName(string Key, string Title, string Unit, Func<SensorReading, double?> Read);

public static class SensorNames
{
    public static IReadOnlyList<SensorName> All { get; } =
    [
        new("cpuTemp", "Processor temperature", "°C", r => r.CpuTempC), new("gpuTemp", "Graphics temperature", "°C", r => r.GpuTempC),
        new("cpuLoad", "Processor use", "%", r => r.CpuLoad), new("gpuLoad", "Graphics use", "%", r => r.GpuLoad),
        new("cpuClock", "Processor clock", "MHz", r => r.CpuMhz), new("gpuClock", "Graphics clock", "MHz", r => r.GpuMhz), new("gpuMemoryClock", "Video memory clock", "MHz", r => r.GpuMemoryMhz),
        new("cpuPower", "Processor power", "W", r => r.CpuWatts), new("gpuPower", "Graphics power", "W", r => r.GpuWatts),
        new("ram", "Memory in use", "%", r => r.MemoryPercent), new("vram", "Video memory in use", "MB", r => r.VramBytes / 1048576),
        new("gpuFan", "Graphics fan", "rpm", r => r.GpuFanRpm), new("gpuFanPercent", "Graphics fan", "%", r => r.GpuFanPercent),
    ];

    public static SensorName? Find(string key) => All.FirstOrDefault(s => s.Key == key);

    /// <summary>Average and range of each sensor that gave at least one reading. The others are left out.</summary>
    public static Dictionary<string, SensorStat> Summarise(IReadOnlyList<SensorReading> readings)
    {
        var d = new Dictionary<string, SensorStat>();
        foreach (var s in All)
        {
            var v = readings.Select(s.Read).OfType<double>().Where(double.IsFinite).ToList();
            if (v.Count > 0) d[s.Key] = new(Math.Round(v.Average(), 2), Math.Round(v.Min(), 2), Math.Round(v.Max(), 2), v.Count);
        }
        return d;
    }

    /// <summary>At most so many readings, each the last of its stretch, so that an hour-long run stays a small file.</summary>
    public static List<SensorReading> Thin(IReadOnlyList<SensorReading> readings, int most)
    {
        if (readings.Count <= most) return [.. readings];
        var step = (double)readings.Count / most;
        return Enumerable.Range(1, most).Select(i => readings[Math.Min(readings.Count, (int)Math.Round(i * step)) - 1]).ToList();
    }
}

/// <summary>Where readings come from; replaced by made-up ones in the tests.</summary>
public interface ISensorSource : IDisposable
{
    /// <param name="at">Seconds since the session began, to put into the reading.</param>
    SensorReading? Read(double at);
}

/// <summary>
/// This PC's sensors, from what Windows and the graphics driver offer without a driver of Amethyst's own. The processor's temperature
/// isn't among them: reading it takes a kernel driver. Reads only when asked.
/// </summary>
public sealed class WindowsSensors : ISensorSource
{
    private readonly ResourceSampler _basic = new();
    private readonly Nvml? _nvidia;
    private IntPtr _query;
    private readonly IntPtr _performance, _power;
    private readonly int? _baseMhz = Hardware.CpuMhz;
    private readonly object _gate = new();

    public WindowsSensors(string? gpu = null)
    {
        _nvidia = Nvml.Open(gpu);
        if (ResourceSampler.PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        IntPtr Add(string path) => ResourceSampler.PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;
        // How fast each processor really ran, as a share of its base clock. Goes above 100 when it boosts; Task Manager shows the same.
        _performance = Add(@"\Processor Information(*)\% Processor Performance");
        _power = Add(@"\Energy Meter(*)\Power");
        ResourceSampler.PdhCollectQueryData(_query);
    }

    public SensorReading? Read(double at)
    {
        lock (_gate)
        {
            if (_basic.Read() is not { } b) return null;
            var counters = _query != IntPtr.Zero && ResourceSampler.PdhCollectQueryData(_query) == 0;
            var performance = counters ? ResourceSampler.Values(_performance) : [];
            var cores = _baseMhz is { } mhz ? performance.Where(p => !p.Name.Contains("_Total")).OrderBy(p => Order(p.Name)).Select(p => p.Value * mhz / 100).ToList() : [];
            var n = _nvidia?.Read();
            return new SensorReading
            {
                At = Math.Round(at, 1), CpuLoad = Round(b.Cpu), CpuMhz = cores.Count > 0 ? Round(cores.Average()) : null, CoreMhz = cores.Count > 0 ? cores : null,
                CpuWatts = counters ? PackageWatts(ResourceSampler.Values(_power)) : null,
                GpuLoad = Round(n?.Load ?? b.Gpu), GpuMhz = n?.Mhz, GpuMemoryMhz = n?.MemoryMhz, GpuTempC = Round(n?.TempC ?? b.GpuSensors?.TemperatureC), GpuWatts = Round(n?.Watts),
                GpuFanRpm = b.GpuSensors?.FanRpm, GpuFanPercent = n?.FanPercent,
                MemoryPercent = b.MemoryUsed is { } used && b.MemoryTotal > 0 ? Round(100 * used / b.MemoryTotal) : null, VramBytes = n?.VramBytes ?? b.VideoMemoryUsed,
            };
        }
    }

    private static double? Round(double? v) => v is { } x ? Math.Round(x, 1) : null;

    /// <summary>"1,12" is thread 12 of group 1.</summary>
    private static int Order(string name) => name.Split(',') is [var g, var t] && int.TryParse(g, out var a) && int.TryParse(t, out var b) ? a * 1000 + b : int.MaxValue;

    /// <summary>
    /// Windows passes on the processor's own energy meter on some PCs, in milliwatts, one instance per part. Only the whole package is
    /// wanted. Anything a desktop processor can't draw is treated as not available.
    /// </summary>
    internal static double? PackageWatts(IEnumerable<(string Name, double Value)> meters)
    {
        var w = meters.Where(m => m.Name.Contains("PKG", StringComparison.OrdinalIgnoreCase)).Sum(m => m.Value) / 1000;
        return w is > 0.5 and < 1500 ? Math.Round(w, 1) : null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _basic.Dispose();
            _nvidia?.Dispose();
            if (_query != IntPtr.Zero) ResourceSampler.PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }
}

/// <summary>
/// NVIDIA's management library, which its driver installs in System32. Read-only: none of its functions that change something are
/// declared here. Each value the card doesn't report is null.
/// </summary>
internal sealed class Nvml : IDisposable
{
    public sealed record Reading(double? Load, double? Mhz, double? MemoryMhz, double? TempC, double? Watts, double? FanPercent, double? VramBytes);

    private IntPtr _device;
    private Nvml(IntPtr device) => _device = device;

    /// <param name="name">The card to read, by the name Windows gives it. The first one when it isn't found.</param>
    public static Nvml? Open(string? name)
    {
        try
        {
            if (nvmlInit_v2() != 0) return null;
            IntPtr found = IntPtr.Zero;
            if (nvmlDeviceGetCount_v2(out var count) == 0)
                for (uint i = 0; i < count; i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i, out var d) != 0) continue;
                    if (found == IntPtr.Zero) found = d;
                    var b = new byte[96];
                    if (name != null && nvmlDeviceGetName(d, b, 96) == 0 && Encoding.ASCII.GetString(b).TrimEnd('\0') == name) { found = d; break; }
                }
            if (found != IntPtr.Zero) return new(found);
            nvmlShutdown();
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException) { } // no NVIDIA driver
        return null;
    }

    public Reading? Read()
    {
        if (_device == IntPtr.Zero) return null;
        try
        {
            return new(nvmlDeviceGetUtilizationRates(_device, out var u) == 0 ? u.Gpu : null,
                nvmlDeviceGetClockInfo(_device, 0, out var clock) == 0 && clock > 0 ? clock : null, nvmlDeviceGetClockInfo(_device, 2, out var memory) == 0 && memory > 0 ? memory : null,
                nvmlDeviceGetTemperature(_device, 0, out var t) == 0 && t is > 0 and < 150 ? t : null, nvmlDeviceGetPowerUsage(_device, out var mw) == 0 && mw > 0 ? mw / 1000.0 : null,
                nvmlDeviceGetFanSpeed(_device, out var fan) == 0 ? fan : null, nvmlDeviceGetMemoryInfo(_device, out var m) == 0 ? m.Used : null);
        }
        catch (EntryPointNotFoundException) { return null; }
    }

    /// <summary>Whether heat holds the clock back at this moment. Null if the driver won't say.</summary>
    public bool? HeldBackByHeat()
    {
        try { return _device != IntPtr.Zero && nvmlDeviceGetCurrentClocksThrottleReasons(_device, out var why) == 0 ? (why & 0x60) != 0 : null; } // software or hardware thermal slowdown
        catch (EntryPointNotFoundException) { return null; }
    }

    public void Dispose()
    {
        if (_device == IntPtr.Zero) return;
        _device = IntPtr.Zero;
        nvmlShutdown();
    }

    [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint Gpu, Memory; }
    [StructLayout(LayoutKind.Sequential)] private struct MemoryInfo { public ulong Total, Free, Used; }

    [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
    [DllImport("nvml.dll")] private static extern int nvmlShutdown();
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint count);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization rates);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out MemoryInfo info);
    [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr device, out ulong reasons);
}
