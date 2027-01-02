using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;
using Amethyst.Core.Power;
using Amethyst.Core.Services;
using Amethyst.Core.Startup;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Diagnostics;

public enum MetricBetter { Lower, Higher, Neither }

/// <summary>One measured number, with how much it moves by itself so that noise isn't reported as a change.</summary>
public sealed record Metric(string Key, string Label, string Unit, double Value, MetricBetter Better, double Noise);

/// <summary>Measurements and settings taken at one moment, for comparing before and after a change.</summary>
public sealed class SystemSnapshot
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTime Taken { get; set; }
    public string AppVersion { get; set; } = "";
    public string Windows { get; set; } = "";
    public double UptimeMinutes { get; set; }
    public List<Metric> Metrics { get; set; } = [];
    /// <summary>Settings by readable name: tweaks, service startup types, startup apps, power plan.</summary>
    public Dictionary<string, string> Config { get; set; } = new();
    public List<string> Notes { get; set; } = [];
}

public enum MetricVerdict { WithinNoise, Better, Worse, Changed }

public sealed record MetricChange(Metric Before, Metric After, MetricVerdict Verdict)
{
    public double Delta => After.Value - Before.Value;
}

public sealed record SnapshotComparison(List<MetricChange> Metrics, List<(string Setting, string Before, string After)> Config, List<string> Cautions);

/// <summary>Takes, stores and compares snapshots. Everything runs once, when asked.</summary>
public static class Snapshots
{
    private static string Folder => AppPaths.Sub("snapshots");

    public static List<SystemSnapshot> All() =>
        Directory.EnumerateFiles(Folder, "*.json").Select(f => Json.Load<SystemSnapshot>(f)).Where(s => s is { Id.Length: > 0 }).OrderByDescending(s => s!.Taken).ToList()!;

    public static void Delete(string id) => File.Delete(FileFor(id));

    private static string FileFor(string id) =>
        id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? Path.Combine(Folder, id + ".json") : throw new ArgumentException("Invalid snapshot id.");

    /// <param name="diskTest">Also writes and reads a 128 MB temporary file.</param>
    public static Task<SystemSnapshot> TakeAsync(string name, bool diskTest, IProgress<string>? progress = null, CancellationToken ct = default) => TakeAsync(name, diskTest, 3000, progress, ct);

    internal static async Task<SystemSnapshot> TakeAsync(string name, bool diskTest, int cpuSampleMs, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var s = new SystemSnapshot
        {
            Id = $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..4]}", Name = name, Taken = DateTime.Now, AppVersion = AppInfo.Version,
            Windows = WindowsVersion.Summary, UptimeMinutes = Environment.TickCount64 / 60000.0,
        };
        if (s.UptimeMinutes < 10) s.Notes.Add("Windows started less than 10 minutes ago, so background work may still be settling.");

        progress?.Report("Measuring processor and memory use while idle (15 seconds)…");
        var (cpu, spread) = await CpuAsync(cpuSampleMs, ct);
        s.Metrics.Add(new("cpu", "Processor use", "%", cpu, MetricBetter.Lower, Math.Max(1.5, spread * 2)));
        if (Memory() is { } m) s.Metrics.Add(new("memory", "Memory in use", "MB", m, MetricBetter.Lower, 250));
        var processes = Process.GetProcesses();
        s.Metrics.Add(new("processes", "Running processes", "", processes.Length, MetricBetter.Lower, 5));
        foreach (var p in processes) p.Dispose();

        progress?.Report("Reading services, startup apps and settings…");
        await Task.Run(() => ReadConfig(s), ct);

        progress?.Report("Measuring network latency and DNS…");
        await NetworkAsync(s, ct);
        if (diskTest)
        {
            progress?.Report("Testing the system drive…");
            try { await Task.Run(() => DiskTest(s, ct), ct); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { s.Notes.Add("The drive test didn't run: " + ex.Message); }
        }
        Json.Save(FileFor(s.Id), s);
        return s;
    }

    /// <summary>Tweaks, service start types, startup apps and the power plan by readable name, without measuring anything.</summary>
    public static Dictionary<string, string> ReadSettings()
    {
        var s = new SystemSnapshot();
        ReadConfig(s);
        return s.Config;
    }

    private static void ReadConfig(SystemSnapshot s)
    {
        void Safe(string what, Action read)
        {
            try { read(); } catch (Exception ex) { s.Notes.Add($"Couldn't read {what}: {ex.Message}"); }
        }
        Safe("services", () =>
        {
            var services = ServiceManager.List();
            s.Metrics.Add(new("services", "Running services", "", services.Count(x => x.Running), MetricBetter.Lower, 3));
            foreach (var x in services) s.Config[$"Service: {x.DisplayName}"] = ServiceStartNames.Label(x.Start);
        });
        Safe("startup apps", () =>
        {
            var apps = StartupManager.List();
            s.Metrics.Add(new("startup", "Startup apps turned on", "", apps.Count(a => a.Enabled), MetricBetter.Lower, 0));
            foreach (var a in apps) s.Config[$"Startup app: {a.Name}"] = a.Enabled ? "On" : "Off";
        });
        Safe("tweaks", () =>
        {
            var engine = new TweakEngine();
            foreach (var t in DefinitionCatalog.Default.Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && !t.Retired))
                s.Config[$"Tweak: {t.Name}"] = engine.Evaluate(t).Status switch { TweakStatus.Applied => "Applied", TweakStatus.Partial => "Partly applied", TweakStatus.NotApplied => "Not applied", _ => "Not available" };
        });
        Safe("the power plan", () => s.Config["Power plan"] = PowerService.ActivePlan()?.Name ?? "Unknown");
    }

    // ---------- Measurements ----------

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

    /// <summary>Average processor use over five samples, and their standard deviation.</summary>
    private static async Task<(double Average, double Spread)> CpuAsync(int sampleMs, CancellationToken ct)
    {
        var samples = new List<double>();
        for (var i = 0; i < 5; i++)
        {
            GetSystemTimes(out var idle1, out var kernel1, out var user1);
            await Task.Delay(sampleMs, ct);
            GetSystemTimes(out var idle2, out var kernel2, out var user2);
            double total = kernel2 - kernel1 + (user2 - user1); // kernel time includes idle time
            if (total > 0) samples.Add(100 * (1 - (idle2 - idle1) / total));
        }
        var avg = samples.Average();
        return (avg, Math.Sqrt(samples.Average(x => (x - avg) * (x - avg))));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong Total, Available, PageTotal, PageAvailable, VirtualTotal, VirtualAvailable, Extended; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);

    private static double? Memory()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) ? (m.Total - m.Available) / 1048576.0 : null;
    }

    private static async Task NetworkAsync(SystemSnapshot s, CancellationToken ct)
    {
        try
        {
            var props = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties()).FirstOrDefault(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)));
            if (props == null) { s.Notes.Add("No network connection, so latency and DNS weren't measured."); return; }
            var gateway = props.GatewayAddresses.First(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)).Address;
            var ping = await LatencyProbe.MeasureAsync(gateway, 20, 100, ct: ct);
            if (ping.Median is { } g1) s.Metrics.Add(new("gateway", "Latency to the router", "ms", g1, MetricBetter.Lower, Math.Max(1, (ping.Jitter ?? 0) * 2)));
            else s.Notes.Add("The router doesn't answer pings, so its latency wasn't measured.");
            var internet = await LatencyProbe.MeasureAsync(IPAddress.Parse("1.1.1.1"), 20, 100, ct: ct);
            if (internet.Median is { } n1) s.Metrics.Add(new("internet", "Latency to the internet (1.1.1.1)", "ms", n1, MetricBetter.Lower, Math.Max(3, (internet.Jitter ?? 0) * 2)));
            var server = props.DnsAddresses.FirstOrDefault(d => d.AddressFamily == AddressFamily.InterNetwork);
            if (server != null)
            {
                var dns = await DnsProbe.TimeServerAsync(server.ToString(), "Current", 3, ct);
                if (dns.Stats.Median is { } d) s.Metrics.Add(new("dns", "DNS lookup", "ms", d, MetricBetter.Lower, Math.Max(3, (dns.Stats.Jitter ?? 0) * 2)));
                s.Config["DNS server"] = server.ToString();
            }
        }
        catch (Exception ex) when (ex is NetworkInformationException or SocketException) { s.Notes.Add("Network measurements failed: " + ex.Message); }
    }

    /// <summary>
    /// Sequential and small random reads from a temporary file, bypassing Windows' file cache so the drive itself is
    /// measured. The file is deleted when it closes.
    /// </summary>
    private static unsafe void DiskTest(SystemSnapshot s, CancellationToken ct)
    {
        const int block = 1 << 20, blocks = 128, small = 4096, reads = 2000;
        const FileOptions noBuffering = (FileOptions)0x20000000;
        var path = Path.Combine(Path.GetTempPath(), $"amethyst-disktest-{Guid.NewGuid():N}.tmp");
        if (new DriveInfo(Path.GetPathRoot(path)!).AvailableFreeSpace < 2L << 30) { s.Notes.Add("Less than 2 GB is free, so the drive test was skipped."); return; }
        var memory = NativeMemory.AlignedAlloc(block, 4096);
        try
        {
            var buffer = new Span<byte>(memory, block);
            Random.Shared.NextBytes(buffer); // compressible data would flatter some drives
            using (var f = File.OpenHandle(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, FileOptions.WriteThrough | noBuffering, (long)block * blocks))
                for (var i = 0; i < blocks; i++) { ct.ThrowIfCancellationRequested(); RandomAccess.Write(f, buffer, (long)i * block); }
            using var h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.None, noBuffering);
            var sw = Stopwatch.StartNew();
            for (var i = 0; i < blocks; i++) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, buffer, (long)i * block); }
            var mbps = blocks / sw.Elapsed.TotalSeconds;
            s.Metrics.Add(new("diskRead", "Drive read speed", "MB/s", mbps, MetricBetter.Higher, mbps * 0.15));
            var random = new Random(1);
            var page = buffer[..small];
            sw.Restart();
            for (var i = 0; i < reads; i++) { ct.ThrowIfCancellationRequested(); RandomAccess.Read(h, page, (long)random.Next(blocks * (block / small)) * small); }
            var us = sw.Elapsed.TotalMicroseconds / reads;
            s.Metrics.Add(new("diskLatency", "Drive small-read latency", "µs", us, MetricBetter.Lower, us * 0.2));
        }
        finally
        {
            NativeMemory.AlignedFree(memory);
            try { File.Delete(path); } catch (IOException) { }
        }
    }

    // ---------- Comparing ----------

    public static SnapshotComparison Compare(SystemSnapshot before, SystemSnapshot after)
    {
        var metrics = new List<MetricChange>();
        foreach (var b in before.Metrics)
        {
            var a = after.Metrics.FirstOrDefault(x => x.Key == b.Key);
            if (a == null) continue;
            var delta = a.Value - b.Value;
            // A change has to be larger than either measurement's own noise to count.
            var verdict = Math.Abs(delta) <= Math.Max(a.Noise, b.Noise) ? MetricVerdict.WithinNoise
                : b.Better == MetricBetter.Neither ? MetricVerdict.Changed
                : delta < 0 == (b.Better == MetricBetter.Lower) ? MetricVerdict.Better : MetricVerdict.Worse;
            metrics.Add(new(b, a, verdict));
        }
        var config = before.Config.Keys.Union(after.Config.Keys).Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(k => (k, before.Config.GetValueOrDefault(k, "Not present"), after.Config.GetValueOrDefault(k, "Not present")))
            .Where(x => x.Item2 != x.Item3).ToList();
        var cautions = new List<string>();
        if (before.Windows != after.Windows) cautions.Add($"Windows was updated between the two ({before.Windows} → {after.Windows}), which can explain differences.");
        if (Math.Min(before.UptimeMinutes, after.UptimeMinutes) < 10 != Math.Max(before.UptimeMinutes, after.UptimeMinutes) < 10)
            cautions.Add("One snapshot was taken right after Windows started and the other wasn't. Compare them at a similar uptime.");
        cautions.Add("One snapshot each way shows what was different at that moment, not what caused it. Repeat both a few times, with the same apps open, before drawing conclusions.");
        return new(metrics, config, cautions);
    }

    public static string Format(double v, string unit)
    {
        var text = unit is "" or "MB" or "MB/s" or "µs" ? v.ToString("#,0") : v.ToString(v < 10 ? "0.0" : "0");
        return unit.Length == 0 ? text : unit == "%" ? text + "%" : $"{text} {unit}";
    }

    public static string VerdictText(MetricVerdict v) => v switch
    {
        MetricVerdict.WithinNoise => "No clear change", MetricVerdict.Better => "Better", MetricVerdict.Worse => "Worse", _ => "Changed",
    };

    public static string Report(SystemSnapshot before, SystemSnapshot after)
    {
        var c = Compare(before, after);
        var sb = new StringBuilder();
        sb.AppendLine("Amethyst Toolkit comparison report").AppendLine();
        sb.AppendLine($"Before: {before.Name}, {before.Taken:g}, Amethyst {before.AppVersion}, {before.Windows}");
        sb.AppendLine($"After:  {after.Name}, {after.Taken:g}, Amethyst {after.AppVersion}, {after.Windows}").AppendLine();
        sb.AppendLine("Measured");
        foreach (var m in c.Metrics)
            sb.AppendLine($"  {m.Before.Label}: {Format(m.Before.Value, m.Before.Unit)} -> {Format(m.After.Value, m.After.Unit)} ({VerdictText(m.Verdict).ToLowerInvariant()}; normal variation about {Format(Math.Max(m.Before.Noise, m.After.Noise), m.Before.Unit)})");
        sb.AppendLine().AppendLine("Settings that differ");
        if (c.Config.Count == 0) sb.AppendLine("  None");
        foreach (var (k, b, a) in c.Config) sb.AppendLine($"  {k}: {b} -> {a}");
        sb.AppendLine().AppendLine("Notes");
        foreach (var n in c.Cautions.Concat(before.Notes.Select(n => "Before: " + n)).Concat(after.Notes.Select(n => "After: " + n))) sb.AppendLine("  " + n);
        return sb.ToString();
    }
}
