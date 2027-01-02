using System.Diagnostics;
using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Diagnostics;

/// <summary>One reading. Null means Windows doesn't report it on this PC.</summary>
public sealed record ResourceSample(double? Cpu, double? Gpu, double? MemoryUsed, double MemoryTotal, double? VideoMemoryUsed, double? DiskActive, double? DiskRead, double? DiskWrite, double? NetworkDown, double? NetworkUp, GpuReading? GpuSensors = null);

/// <summary>
/// Reads processor, memory, GPU, disk and network use from Windows' performance counters, for whoever holds it.
/// There is no timer in here and nothing outlives <see cref="Dispose"/>: the page asks for a reading while it is open.
/// </summary>
public sealed class ResourceSampler : IDisposable
{
    private const uint NoCap = 0x8000, Double = 0x200;
    private IntPtr _query;
    private readonly IntPtr _gpu, _vram, _diskIdle, _diskRead, _diskWrite, _netIn, _netOut;
    private (long Idle, long Total) _cpu;
    private readonly object _gate = new();

    public ResourceSampler()
    {
        _cpu = CpuTimes();
        if (PdhOpenQueryW(null, IntPtr.Zero, out _query) != 0) { _query = IntPtr.Zero; return; }
        // English names work on every language of Windows.
        _gpu = Add(@"\GPU Engine(*)\Utilization Percentage");
        _vram = Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
        _diskIdle = Add(@"\PhysicalDisk(_Total)\% Idle Time");
        _diskRead = Add(@"\PhysicalDisk(_Total)\Disk Read Bytes/sec");
        _diskWrite = Add(@"\PhysicalDisk(_Total)\Disk Write Bytes/sec");
        _netIn = Add(@"\Network Interface(*)\Bytes Received/sec");
        _netOut = Add(@"\Network Interface(*)\Bytes Sent/sec");
        PdhCollectQueryData(_query); // rates need two readings
    }

    private IntPtr Add(string path) => PdhAddEnglishCounterW(_query, path, IntPtr.Zero, out var c) == 0 ? c : IntPtr.Zero;

    /// <summary>Takes a reading; rates cover the time since the last one. Safe to call from any thread.</summary>
    public ResourceSample? Read()
    {
        lock (_gate)
        {
            if (_disposed) return null;
            var now = CpuTimes();
            var total = now.Total - _cpu.Total;
            double? cpu = total > 0 ? Math.Clamp(100.0 * (1 - (double)(now.Idle - _cpu.Idle) / total), 0, 100) : null;
            _cpu = now;
            var ok = _query != IntPtr.Zero && PdhCollectQueryData(_query) == 0;
            var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
            var memory = GlobalMemoryStatusEx(ref m);
            // Several interfaces can carry the same traffic (bridges, VPNs), so the busiest one is shown, not the sum.
            return new(cpu, ok ? GpuUse(Values(_gpu)) : null, memory ? m.Total - m.Available : null, memory ? m.Total : 0,
                ok ? Values(_vram).Select(v => (double?)v.Value).Max() : null,
                ok && Value(_diskIdle) is { } idle ? Math.Clamp(100 - idle, 0, 100) : null, ok ? Value(_diskRead) : null, ok ? Value(_diskWrite) : null,
                ok ? Values(_netIn).Select(v => (double?)v.Value).Max() : null, ok ? Values(_netOut).Select(v => (double?)v.Value).Max() : null,
                GpuSensors.Read());
        }
    }

    /// <summary>
    /// Windows reports each process on each engine. Like Task Manager: add up every process per engine, then take
    /// the busiest engine. Instances look like "pid_1234_luid_0x0_0xABCD_phys_0_eng_0_engtype_3D".
    /// </summary>
    internal static double? GpuUse(IEnumerable<(string Name, double Value)> engines)
    {
        var sums = new Dictionary<string, double>();
        foreach (var (name, value) in engines)
        {
            var i = name.IndexOf("_luid_", StringComparison.Ordinal);
            var key = i >= 0 ? name[i..] : name;
            sums[key] = sums.GetValueOrDefault(key) + value;
        }
        return sums.Count == 0 ? null : Math.Clamp(sums.Values.Max(), 0, 100);
    }

    internal static double? Value(IntPtr counter) =>
        counter != IntPtr.Zero && PdhGetFormattedCounterValue(counter, Double | NoCap, IntPtr.Zero, out var v) == 0 && v.Status <= 1 ? v.Value : null;

    internal static List<(string Name, double Value)> Values(IntPtr counter)
    {
        var list = new List<(string, double)>();
        if (counter == IntPtr.Zero) return list;
        uint size = 0;
        PdhGetFormattedCounterArrayW(counter, Double | NoCap, ref size, out _, IntPtr.Zero);
        if (size == 0) return list;
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(counter, Double | NoCap, ref size, out var count, buffer) != 0) return list;
            var item = Marshal.SizeOf<CounterItem>();
            for (var i = 0; i < count; i++)
            {
                var x = Marshal.PtrToStructure<CounterItem>(buffer + i * item);
                if (x.Value.Status <= 1) list.Add((Marshal.PtrToStringUni(x.Name) ?? "", x.Value.Value));
            }
        }
        finally { Marshal.FreeHGlobal(buffer); }
        return list;
    }

    private static (long Idle, long Total) CpuTimes() => GetSystemTimes(out var idle, out var kernel, out var user) ? (idle, kernel + user) : (0, 0); // kernel includes idle

    private bool _disposed;
    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_query != IntPtr.Zero) PdhCloseQuery(_query);
            _query = IntPtr.Zero;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended; }
    [StructLayout(LayoutKind.Explicit, Size = 16)]
    private struct CounterValue { [FieldOffset(0)] public uint Status; [FieldOffset(8)] public double Value; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterItem { public IntPtr Name; public CounterValue Value; }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] internal static extern uint PdhOpenQueryW(string? source, IntPtr user, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] internal static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr user, out IntPtr counter);
    [DllImport("pdh.dll")] internal static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] internal static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint size, out uint count, IntPtr buffer);
}

/// <summary>Processes with the same name, together: a browser is one row, not thirty.</summary>
public sealed record ProcessGroup(string Name, int Count, double? Cpu, long Memory);

/// <summary>Lists what is running. Processor use is the share since the previous call, so the first call has none.</summary>
public sealed class ProcessSampler
{
    private Dictionary<int, (DateTime Started, TimeSpan Cpu)> _last = [];
    private long _at;

    public List<ProcessGroup> Read()
    {
        var now = Stopwatch.GetTimestamp();
        var elapsed = _at == 0 ? 0 : Stopwatch.GetElapsedTime(_at, now).TotalMilliseconds * Environment.ProcessorCount;
        var seen = new Dictionary<int, (DateTime, TimeSpan)>();
        var groups = new Dictionary<string, (int Count, double Cpu, bool Known, long Memory)>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0) continue; // the idle process is unused time, not a program
                double used = 0;
                var known = false;
                long memory = 0;
                string name;
                try { name = p.ProcessName; memory = p.WorkingSet64; }
                catch (InvalidOperationException) { continue; } // ended meanwhile
                try
                {
                    var (start, cpu) = (p.StartTime, p.TotalProcessorTime);
                    seen[p.Id] = (start, cpu);
                    if (elapsed > 0 && _last.TryGetValue(p.Id, out var before) && before.Started == start) { used = (cpu - before.Cpu).TotalMilliseconds; known = true; }
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { } // protected by Windows, or just ended
                var g = groups.GetValueOrDefault(name);
                groups[name] = (g.Count + 1, g.Cpu + used, g.Known || known, g.Memory + memory);
            }
        }
        _last = seen;
        _at = now;
        return groups.Select(g => new ProcessGroup(g.Key, g.Value.Count, g.Value.Known ? Math.Clamp(100 * g.Value.Cpu / elapsed, 0, 100) : null, g.Value.Memory)).ToList();
    }
}
