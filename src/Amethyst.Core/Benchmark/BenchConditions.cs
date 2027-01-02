using System.Runtime.InteropServices;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Power;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Benchmark;

/// <summary>Describes the PC and its state for a session, and looks for things that would distort a run. Read-only.</summary>
public static class BenchConditions
{
    public static BenchHardware Hardware()
    {
        var s = SystemInfoService.Collect();
        var h = new BenchHardware { Cpu = s.Cpu, Cores = s.Cores, Threads = s.Threads, Gpus = s.Gpus.Select(g => g.Name).ToList(), MemoryBytes = s.MemoryBytes, Motherboard = s.Motherboard, Bios = s.Bios };
        h.Memory = $"{s.MemoryBytes / 1073741824.0:0} GB";
        try
        {
            var (modules, _) = MemoryModules.Read();
            if (modules.Count > 0)
            {
                h.MemoryMts = modules.Min(m => m.SpeedMts);
                h.Memory = string.Join(" + ", modules.GroupBy(m => (m.Bytes, m.Type)).Select(g => $"{g.Count()} × {g.Key.Bytes >> 30} GB {g.Key.Type}".TrimEnd())) + (h.MemoryMts is { } v ? $" at {v} MT/s" : "");
            }
        }
        catch (Exception ex) { Log.Warn("Memory modules: " + ex.Message); }
        try { h.Storage = StorageDevices.List().Select(d => $"{d.Model} ({d.Kind}, {d.Bytes / 1e9:#,0} GB){(d.Letters.Length > 0 ? " " + d.Letters : "")}").ToList(); }
        catch (Exception ex) { Log.Warn("Disks: " + ex.Message); }
        return h;
    }

    public static BenchEnvironment Environment()
    {
        var s = SystemInfoService.Collect();
        var e = new BenchEnvironment
        {
            Windows = s.Windows, WindowsBuild = s.Build, PowerPlan = PowerService.ActivePlan()?.Name ?? "", OnBattery = PowerService.OnBattery,
            Runtime = RuntimeInformation.FrameworkDescription, UptimeMinutes = Math.Round(System.Environment.TickCount64 / 60000.0, 1),
        };
        foreach (var g in s.Gpus) e.GpuDrivers[g.Name] = g.NvidiaVersion ?? g.DriverVersion;
        try { e.Displays = Checkup.SystemChecks.Displays().Select(d => $"{d.Width}×{d.Height} at {d.Hz} Hz").ToList(); }
        catch (Exception ex) { Log.Warn("Displays: " + ex.Message); }
        return e;
    }

    /// <summary>Three seconds of readings, then a verdict on each thing that matters.</summary>
    /// <param name="compareWith">The session this run will be held against, to point out a different power plan before the run and not after it.</param>
    public static async Task<List<PreflightCheck>> CheckAsync(ISensorSource sensors, BenchEnvironment now, BenchSession? compareWith, CancellationToken ct)
    {
        var readings = new List<SensorReading>();
        for (var i = 0; i < 4; i++)
        {
            // The first one covers the time before this, when Amethyst itself was reading the hardware.
            if (i > 0) await Task.Delay(1000, ct);
            if (await Task.Run(() => sensors.Read(0), ct) is { } r && i > 0) readings.Add(r);
        }
        bool? hot = null;
        try { using var n = Nvml.Open(null); hot = n?.HeldBackByHeat(); } catch (Exception ex) { Log.Warn("Graphics card: " + ex.Message); }
        return Judge(readings, now, hot, QuietMode.FullScreenAppActive, compareWith);
    }

    internal static List<PreflightCheck> Judge(IReadOnlyList<SensorReading> r, BenchEnvironment now, bool? gpuHeldBack, bool fullScreen, BenchSession? compareWith)
    {
        double? Average(Func<SensorReading, double?> f) => r.Select(f).OfType<double>().ToList() is { Count: > 0 } v ? v.Average() : null;
        var list = new List<PreflightCheck>();
        void Load(string key, string title, double? load, string what)
        {
            if (load is not { } l) { list.Add(new(key, title, PreflightLevel.Unknown, $"Windows doesn't report how busy the {what} is.")); return; }
            list.Add(new(key, title, l > 15 ? PreflightLevel.Warning : l > 6 ? PreflightLevel.Info : PreflightLevel.Ok, l > 15 ? $"The {what} was already {l:0}% busy before the run. Close other programs for results you can trust." : $"The {what} was {l:0}% busy."));
        }
        Load("cpu", "Other programs on the processor", Average(x => x.CpuLoad), "processor");
        Load("gpu", "Other programs on the graphics card", Average(x => x.GpuLoad), "graphics card");
        if (Average(x => x.MemoryPercent) is { } m) list.Add(new("memory", "Memory", m > 85 ? PreflightLevel.Warning : PreflightLevel.Ok, m > 85 ? $"{m:0}% of the memory is in use. Windows may have to swap during the run." : $"{m:0}% of the memory is in use."));
        var temp = Average(x => x.GpuTempC);
        list.Add(gpuHeldBack == true ? new("gpuHeat", "Graphics card temperature", PreflightLevel.Warning, "The graphics card is slowing itself down because it's hot. Let it cool first.")
            : temp is { } t ? new("gpuHeat", "Graphics card temperature", t >= 75 ? PreflightLevel.Warning : PreflightLevel.Ok, t >= 75 ? $"The graphics card is {t:0} °C before the run has started. Let it cool first." : $"{t:0} °C before the run.")
            : new("gpuHeat", "Graphics card temperature", PreflightLevel.Unknown, "The graphics card doesn't report its temperature."));
        list.Add(new("cpuHeat", "Processor temperature", PreflightLevel.Unknown, "Windows has no source for it, so it can't be checked. Sustained load shows whether the processor slows down."));
        list.Add(now.OnBattery == true ? new("battery", "Power source", PreflightLevel.Warning, "The PC runs on battery, which limits its speed. Plug it in.") : new("battery", "Power source", now.OnBattery == null ? PreflightLevel.Unknown : PreflightLevel.Ok, now.OnBattery == null ? "Windows doesn't say." : "Plugged in."));
        list.Add(new("power", "Power plan", PreflightLevel.Info, now.PowerPlan.Length > 0 ? now.PowerPlan : "Not known"));
        if (compareWith != null && compareWith.Environment.PowerPlan != now.PowerPlan)
            list[^1] = new("power", "Power plan", PreflightLevel.Warning, $"The power plan is {now.PowerPlan} now, but was {compareWith.Environment.PowerPlan} in the session you compare with. Unless that is what you are testing, set the same one.");
        if (now.UptimeMinutes < 10) list.Add(new("uptime", "Time since Windows started", PreflightLevel.Warning, "Windows started less than ten minutes ago and may still be busy with its own work."));
        if (fullScreen) list.Add(new("fullscreen", "Full-screen program", PreflightLevel.Warning, "A full-screen program or game is running and will take part in every result."));
        return list;
    }
}
