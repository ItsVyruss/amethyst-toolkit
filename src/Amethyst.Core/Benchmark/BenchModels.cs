using System.Text.Json.Serialization;
using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

public enum BenchCategory { Cpu, Gpu, Memory, Storage, Gaming, Responsiveness, Latency }

/// <summary>Where a number comes from. Estimated values are never used to decide whether something got faster.</summary>
public enum MetricSource { Measured, Derived, Estimated }

public enum ResultStatus { Completed, Cancelled, Failed, Unsupported, Skipped }

public enum SessionStatus { Running, Completed, Partial, Cancelled, Failed, Interrupted }

/// <summary>One measured quantity with every repeat of it. What is shown is the average; the repeats say how far it can be trusted.</summary>
public sealed class BenchMetric
{
    public string Key { get; set; } = "";
    public string Label { get; set; } = "";
    public string Unit { get; set; } = "";
    public MetricBetter Better { get; set; } = MetricBetter.Higher;
    public MetricSource Source { get; set; } = MetricSource.Measured;
    /// <summary>The figures a test is mainly about. Conclusions about a change are drawn from these.</summary>
    public bool Primary { get; set; }
    public List<double> Samples { get; set; } = [];

    [JsonIgnore] public double Mean => BenchStats.Mean(Samples);
    [JsonIgnore] public double StdDev => BenchStats.StdDev(Samples);
    /// <summary>Standard deviation as a percentage of the average. Null with a single sample.</summary>
    [JsonIgnore] public double? Variation => BenchStats.VariationPercent(Samples);
}

/// <summary>Values along an axis, such as throughput over time or latency by buffer size.</summary>
public sealed class BenchSeries
{
    public string Name { get; set; } = "";
    public string XUnit { get; set; } = "";
    public string YUnit { get; set; } = "";
    public List<double> X { get; set; } = [];
    public List<double> Y { get; set; } = [];
    /// <summary>Names for the X values, when they aren't just numbers.</summary>
    public List<string>? Labels { get; set; }
}

/// <summary>A sensor's range while a test ran. A sensor that gave no reading has no entry at all, so it can't pass for zero.</summary>
public sealed record SensorStat(double Average, double Min, double Max, int Count);

public sealed class BenchResult
{
    public string TestId { get; set; } = "";
    public BenchCategory Category { get; set; }
    public string Title { get; set; } = "";
    /// <summary>Raised whenever the workload changes. Results of different versions are never compared.</summary>
    public int EngineVersion { get; set; }
    public ResultStatus Status { get; set; }
    public string Message { get; set; } = "";
    public double Seconds { get; set; }
    /// <summary>Everything about the workload that has to be equal for two results to be comparable.</summary>
    public SortedDictionary<string, string> Config { get; set; } = new(StringComparer.Ordinal);
    /// <summary>Things worth knowing that don't affect comparability.</summary>
    public SortedDictionary<string, string> Details { get; set; } = new(StringComparer.Ordinal);
    public List<BenchMetric> Metrics { get; set; } = [];
    public List<BenchSeries> Series { get; set; } = [];
    public Dictionary<string, SensorStat> Sensors { get; set; } = [];
    /// <summary>The file with every frame time, for captures of a game. Kept apart so the history stays quick to read.</summary>
    public string? FramesFile { get; set; }

    [JsonIgnore] public string ConfigKey => $"{TestId}|v{EngineVersion}|" + string.Join(";", Config.Select(c => $"{c.Key}={c.Value}"));

    public void Add(string key, string label, string unit, MetricBetter better, IEnumerable<double> samples, bool primary = false, MetricSource source = MetricSource.Measured)
    {
        var list = samples.Where(double.IsFinite).ToList();
        if (list.Count > 0) Metrics.Add(new BenchMetric { Key = key, Label = label, Unit = unit, Better = better, Samples = list, Primary = primary, Source = source });
    }
}

/// <summary>The machine. Two sessions whose parts differ aren't measurements of the same PC.</summary>
public sealed class BenchHardware
{
    public string Cpu { get; set; } = "";
    public int Cores { get; set; }
    public int Threads { get; set; }
    public List<string> Gpus { get; set; } = [];
    public long MemoryBytes { get; set; }
    public string Memory { get; set; } = "";
    public int? MemoryMts { get; set; }
    public string Motherboard { get; set; } = "";
    public string Bios { get; set; } = "";
    public List<string> Storage { get; set; } = [];
}

public sealed class BenchEnvironment
{
    public string Windows { get; set; } = "";
    public int WindowsBuild { get; set; }
    /// <summary>Graphics card name to driver version.</summary>
    public Dictionary<string, string> GpuDrivers { get; set; } = [];
    public string PowerPlan { get; set; } = "";
    public bool? OnBattery { get; set; }
    /// <summary>For example "2560x1440 at 240 Hz (primary)".</summary>
    public List<string> Displays { get; set; } = [];
    public string Runtime { get; set; } = "";
    public double UptimeMinutes { get; set; }
}

public enum PreflightLevel { Ok, Info, Warning, Unknown }

/// <summary>Something checked before a run that could distort it.</summary>
public sealed record PreflightCheck(string Key, string Title, PreflightLevel Level, string Detail);

/// <summary>One reading of the sensors. Null means the sensor isn't available, never zero.</summary>
public sealed record SensorReading
{
    /// <summary>Seconds since the session started.</summary>
    public double At { get; init; }
    public double? CpuLoad { get; init; }
    public double? CpuMhz { get; init; }
    public double? CpuTempC { get; init; }
    public double? CpuWatts { get; init; }
    public double? GpuLoad { get; init; }
    public double? GpuMhz { get; init; }
    public double? GpuMemoryMhz { get; init; }
    public double? GpuTempC { get; init; }
    public double? GpuWatts { get; init; }
    public double? GpuFanRpm { get; init; }
    public double? GpuFanPercent { get; init; }
    public double? MemoryPercent { get; init; }
    public double? VramBytes { get; init; }
    /// <summary>Per logical processor. Shown live and averaged per test, not stored with every reading.</summary>
    [JsonIgnore] public IReadOnlyList<double>? CoreMhz { get; init; }
}

public sealed class BenchSession
{
    public int Schema { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Notes { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime? Finished { get; set; }
    public SessionStatus Status { get; set; }
    public string AppVersion { get; set; } = "";
    public string BenchVersion { get; set; } = "";
    public string ProfileId { get; set; } = "";
    public string ProfileName { get; set; } = "";
    /// <summary>"local", or "imported" for a file that came from elsewhere.</summary>
    public string Origin { get; set; } = "local";
    public BenchHardware Hardware { get; set; } = new();
    public BenchEnvironment Environment { get; set; } = new();
    public List<PreflightCheck> Preflight { get; set; } = [];
    /// <summary>Tweaks, power plan and the like at the time, by readable name.</summary>
    public SortedDictionary<string, string> Optimizations { get; set; } = new(StringComparer.Ordinal);
    public List<BenchResult> Results { get; set; } = [];
    public List<SensorReading> Readings { get; set; } = [];

    public BenchResult? Result(string testId) => Results.FirstOrDefault(r => r.TestId == testId);
}

/// <summary>A test to run and how. What is null uses the test's own default.</summary>
public sealed class BenchStep
{
    public string TestId { get; set; } = "";
    public int? Repeats { get; set; }
    /// <summary>Length of one measurement.</summary>
    public double? Seconds { get; set; }
    /// <summary>Storage tests: the drive letter, such as "D:".</summary>
    public string? Drive { get; set; }
    /// <summary>Storage tests: size of the test file.</summary>
    public int? SizeMb { get; set; }
    /// <summary>GPU tests: the adapter's position in the list of compatible ones.</summary>
    public int? Adapter { get; set; }

    public BenchStep Copy() => (BenchStep)MemberwiseClone();
}

public sealed class BenchProfile
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    [JsonIgnore] public bool BuiltIn { get; set; }
    public List<BenchStep> Steps { get; set; } = [];
}
