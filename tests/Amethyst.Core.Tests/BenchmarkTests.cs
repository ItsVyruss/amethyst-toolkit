using System.Text.Json;
using Amethyst.Core.Benchmark;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Tests;

/// <summary>
/// Needs the real drive, memory or scheduler. Runs on the build server, and elsewhere only when AMETHYST_BENCH_TESTS=1, so that running
/// the tests never benchmarks somebody's PC.
/// </summary>
public sealed class RealHardwareFactAttribute : FactAttribute
{
    public RealHardwareFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("CI") != "true" && Environment.GetEnvironmentVariable("AMETHYST_BENCH_TESTS") != "1") Skip = "Benchmarks real hardware. Set AMETHYST_BENCH_TESTS=1 to run it.";
    }
}

[Collection("registry")]
public class BenchmarkTests
{
    // ---------- Made-up hardware ----------

    private sealed class FakeExecutor(Func<BenchStep, BenchResult> run) : IBenchExecutor
    {
        public Task<BenchResult> RunAsync(BenchStep step, Action<BenchProgress> report, CancellationToken ct) { report(new(0.5, "Half")); ct.ThrowIfCancellationRequested(); return Task.FromResult(run(step)); }
    }

    private sealed class FakeSensors(Func<double, SensorReading?> read) : ISensorSource
    {
        public SensorReading? Read(double at) => read(at);
        public void Dispose() { }
    }

    private sealed class FakeDrive : IStorageTarget
    {
        public List<StoragePass> Passes { get; } = [];
        public bool Closed { get; private set; }
        public Func<StoragePass, StoragePassResult>? OnRun { get; init; }
        private static StoragePassResult Result(long bytes, long operations)
        {
            var h = new LatencyHistogram();
            for (var i = 1; i <= 100; i++) h.Add(i);
            return new(bytes, operations, 2, h);
        }
        public StoragePassResult Fill(Action<long, double>? progress, CancellationToken ct)
        {
            for (var i = 1; i <= 4; i++) progress?.Invoke(i * 100_000_000L, i * (i < 3 ? 1 : 2));
            return Result(1 << 30, 1024);
        }
        public StoragePassResult Run(StoragePass pass, CancellationToken ct) { ct.ThrowIfCancellationRequested(); Passes.Add(pass); return OnRun?.Invoke(pass) ?? Result(200_000_000, 200_000_000 / pass.BlockBytes); }
        public void Dispose() => Closed = true;
    }

    private static readonly BenchDrive Drive = new("X:", "Made-up SSD", "NVMe SSD", "NTFS", 500L << 30, 1000L << 30, DiskHealth.Good, @"X:\AmethystBenchmark", false);

    private static BenchSetting Pc(string cpu = "Made-up CPU", string plan = "Balanced") => new(
        new BenchHardware { Cpu = cpu, Cores = 8, Threads = 16, Gpus = ["Made-up GPU"], MemoryBytes = 32L << 30, MemoryMts = 6000, Motherboard = "Board", Memory = "2 × 16 GB DDR5 at 6000 MT/s" },
        new BenchEnvironment { Windows = "Windows 11", PowerPlan = plan, GpuDrivers = { ["Made-up GPU"] = "600.01" }, UptimeMinutes = 60, OnBattery = false, Runtime = ".NET" }, [], new Dictionary<string, string> { ["Power plan"] = plan });

    private static BenchResult Result(string test, double[] samples, string config = "a", MetricBetter better = MetricBetter.Higher)
    {
        var t = BenchCatalog.Find(test)!;
        var r = new BenchResult { TestId = test, Category = t.Category, Title = t.Title, EngineVersion = t.Version, Status = ResultStatus.Completed };
        r.Config["Setting"] = config;
        r.Add("m", "Metric", "MB/s", better, samples, primary: true);
        return r;
    }

    private static BenchSession Session(double[] samples, BenchSetting? pc = null, string config = "a", string test = "cpu.single", MetricBetter better = MetricBetter.Higher)
    {
        pc ??= Pc();
        return new()
        {
            Id = BenchStore.NewId(), Name = "S", Started = DateTime.Now, Status = SessionStatus.Completed, BenchVersion = BenchCatalog.SuiteVersion, Hardware = pc.Hardware, Environment = pc.Environment,
            Optimizations = new(pc.Settings.ToDictionary(), StringComparer.Ordinal), Results = [Result(test, samples, config, better)],
        };
    }

    private static BenchProfile Profile(params string[] tests) => new() { Id = "p", Name = "P", Steps = tests.Select(t => new BenchStep { TestId = t }).ToList() };
    private static BenchRunner Runner(Func<BenchStep, BenchResult> run, Func<double, SensorReading?>? sensors = null) => new(new FakeExecutor(run), new FakeSensors(sensors ?? (_ => null))) { Pause = 0, SensorInterval = TimeSpan.FromMilliseconds(5) };

    // ---------- Statistics ----------

    [Fact]
    public void Averages_and_variation()
    {
        double[] v = [2, 4, 4, 4, 5, 5, 7, 9];
        Assert.Equal(5, BenchStats.Mean(v));
        Assert.Equal(2.138, BenchStats.StdDev(v), 3);
        Assert.Equal(42.76, BenchStats.VariationPercent(v)!.Value, 2);
        Assert.Equal(4.5, BenchStats.Median(v));
        Assert.Equal(0, BenchStats.StdDev([3]));
        Assert.Null(BenchStats.VariationPercent([3]));
        Assert.Null(BenchStats.VariationPercent([-1, 1]));
        Assert.Equal(6, BenchStats.GeoMean([4, 9]), 10);
    }

    [Theory]
    [InlineData(100, 110, 10.0)]
    [InlineData(100, 90, -10.0)]
    [InlineData(200, 200, 0.0)]
    [InlineData(-50, -25, 50.0)]
    [InlineData(0, 5, null)]
    [InlineData(5, double.NaN, null)]
    public void Percentage_change(double before, double after, double? expected) => Assert.Equal(expected, BenchStats.PercentChange(before, after));

    /// <summary>Against the values printed in statistical tables.</summary>
    [Theory]
    [InlineData(0.975, 1, 12.706)]
    [InlineData(0.975, 4, 2.776)]
    [InlineData(0.995, 4, 4.604)]
    [InlineData(0.975, 30, 2.042)]
    [InlineData(0.995, 1e6, 2.576)]
    public void Student_t_matches_the_tables(double p, double df, double expected) => Assert.Equal(expected, BenchStats.StudentT(p, df), 3);

    [Fact]
    public void The_interval_of_a_difference_is_welchs()
    {
        // Means 10 and 12, both with standard deviation 1 and n = 3: 2 ± 2.776 × sqrt(2/3).
        var (low, high) = BenchStats.DifferenceInterval([9, 10, 11], [11, 12, 13], 0.95);
        Assert.Equal(2 - 2.2668, low, 3);
        Assert.Equal(2 + 2.2668, high, 3);
        Assert.Equal((double.NegativeInfinity, double.PositiveInfinity), BenchStats.DifferenceInterval([1], [2, 3], 0.95));
        Assert.Equal((1, 1), BenchStats.DifferenceInterval([1, 1], [2, 2], 0.95));
    }

    [Fact]
    public void The_histogram_finds_percentiles_closely()
    {
        var h = new LatencyHistogram();
        for (var i = 1; i <= 10_000; i++) h.Add(i / 10.0);
        Assert.Equal(500.05, h.Average, 2);
        Assert.InRange(h.Percentile(50), 490, 510);
        Assert.InRange(h.Percentile(99), 975, 1000);
        Assert.Equal(1000, h.Max);
        Assert.True(double.IsNaN(new LatencyHistogram().Percentile(50)));
    }

    // ---------- Comparing ----------

    [Theory]
    [InlineData(new double[] { 100, 101, 99 }, new double[] { 120, 121, 119 }, MetricBetter.Higher, true, BenchVerdict.Improved)]
    [InlineData(new double[] { 100, 101, 99 }, new double[] { 120, 121, 119 }, MetricBetter.Lower, true, BenchVerdict.Degraded)]
    [InlineData(new double[] { 100, 101, 99 }, new double[] { 120, 121, 119 }, MetricBetter.Higher, false, BenchVerdict.LikelyImproved)]
    [InlineData(new double[] { 100, 101, 99 }, new double[] { 80, 81, 79 }, MetricBetter.Higher, false, BenchVerdict.LikelyDegraded)]
    [InlineData(new double[] { 100 }, new double[] { 150 }, MetricBetter.Higher, true, BenchVerdict.Inconclusive)] // one test proves nothing
    [InlineData(new double[] { 100, 130, 70 }, new double[] { 110, 140, 80 }, MetricBetter.Higher, true, BenchVerdict.Inconclusive)] // noise
    [InlineData(new double[] { 100, 100.01, 99.99 }, new double[] { 100.3, 100.31, 100.29 }, MetricBetter.Higher, true, BenchVerdict.NoRealChange)] // steady, but smaller than the test's own noise
    [InlineData(new double[] { 0, 0, 0 }, new double[] { 1, 1, 1 }, MetricBetter.Higher, true, BenchVerdict.Inconclusive)]
    public void Verdicts(double[] before, double[] after, MetricBetter better, bool bySession, BenchVerdict expected) => Assert.Equal(expected, BenchCompare.Judge(before, after, better, 1, bySession).Verdict);

    [Fact]
    public void One_session_each_way_is_never_called_proven_and_three_are()
    {
        var one = BenchCompare.Compare([Session([100, 101, 99, 100])], [Session([120, 121, 119, 120])]);
        Assert.Equal(BenchVerdict.LikelyImproved, Assert.Single(one.Metrics).Verdict);
        Assert.Equal("Probably improved", one.Headline);
        Assert.Contains("three sessions", one.Explanation);
        Assert.Equal(20, one.Metrics[0].Percent!.Value, 6);
        Assert.Equal(20, one.Metrics[0].Difference, 6);
        BenchSession[] before = [Session([100, 102]), Session([99, 101]), Session([100, 100])], after = [Session([120, 122]), Session([119, 121]), Session([121, 119])];
        var three = BenchCompare.Compare(before, after);
        Assert.Equal(BenchVerdict.Improved, three.Metrics[0].Verdict);
        Assert.Equal([101, 100, 100], three.Metrics[0].Before); // averages of the sessions, not their repeats
        Assert.Equal("Improved", three.Headline);
        Assert.Equal("Got worse", BenchCompare.Compare(after, before).Headline);
        Assert.Equal("Inconclusive", BenchCompare.Compare([Session([100])], [Session([150])]).Headline);
    }

    [Fact]
    public void Different_hardware_settings_or_versions_give_no_verdict()
    {
        var a = Session([100, 101, 99]);
        var cpu = BenchCompare.Compare([a], [Session([200, 201, 199], Pc("Another CPU"))]);
        Assert.False(cpu.Comparable);
        Assert.Equal("Not comparable", cpu.Headline);
        Assert.All(cpu.Metrics, m => Assert.Equal(BenchVerdict.NotComparable, m.Verdict));
        var config = BenchCompare.Compare([a], [Session([200, 201, 199], config: "b")]);
        Assert.True(config.Comparable);
        Assert.Equal(BenchVerdict.NotComparable, config.Metrics[0].Verdict);
        Assert.Contains("Setting", config.Metrics[0].Why);
        var newer = Session([200, 201, 199]);
        newer.Results[0].EngineVersion++;
        Assert.Equal(BenchVerdict.NotComparable, BenchCompare.Compare([a], [newer]).Metrics[0].Verdict);
        Assert.False(BenchCompare.Compare([a], [a]).Comparable);
        var failed = Session([1, 2, 3]);
        failed.Results[0].Status = ResultStatus.Failed;
        Assert.Equal("Nothing to compare", BenchCompare.Compare([a], [failed]).Headline);
    }

    [Fact]
    public void A_different_power_plan_or_driver_is_pointed_out_and_listed()
    {
        var b = Session([120, 121, 119], Pc(plan: "High performance"));
        b.Environment.GpuDrivers["Made-up GPU"] = "610.00";
        b.Results[0].Sensors["gpuTemp"] = new(70, 60, 80, 9);
        var a = Session([100, 101, 99]);
        a.Results[0].Sensors["gpuTemp"] = new(65, 60, 70, 9);
        var c = BenchCompare.Compare([a], [b]);
        Assert.True(c.Comparable);
        Assert.Contains(c.Issues, i => i.Text.Contains("power plan"));
        Assert.Contains(c.Issues, i => i.Text.Contains("600.01 to 610.00"));
        Assert.Equal(new ConfigDifference("Power plan", "Balanced", "High performance"), Assert.Single(c.Changes));
        var temperature = c.Metrics.Single(m => m.Key == "sensor.gpuTemp");
        Assert.Equal(5, temperature.Difference);
        Assert.Equal(BenchVerdict.Information, temperature.Verdict);
    }

    // ---------- Catalogue and profiles ----------

    [Fact]
    public void Every_profile_uses_known_tests_and_stays_within_limits()
    {
        Assert.Equal(BenchCatalog.Tests.Count, BenchCatalog.Tests.Select(t => t.Id).Distinct().Count());
        foreach (var s in BenchCatalog.BuiltIn.SelectMany(p => p.Steps))
        {
            Assert.True(BenchCatalog.Find(s.TestId)!.Runnable);
            Assert.InRange(BenchCatalog.EstimateSeconds(s), 1, 700);
        }
        Assert.DoesNotContain(BenchCatalog.BuiltIn.SelectMany(p => p.Steps), s => s.TestId == "storage.sustained"); // only ever by choice
        var wild = BenchCatalog.Clamp(new BenchStep { TestId = "storage.random", Repeats = 9999, Seconds = double.NaN, SizeMb = int.MaxValue });
        Assert.Equal((20, 2, 65536), (wild.Repeats, wild.Seconds, wild.SizeMb));
        Assert.Contains("can't prove", BenchCatalog.BuiltIn.Single(p => p.Id == "observe").Description);
    }

    [Fact]
    public void Custom_profiles_are_stored_and_unknown_tests_dropped()
    {
        using var env = new TestEnv();
        var p = Profile("cpu.single", "no.such.test", BenchCatalog.GameCapture);
        BenchStore.SaveProfile(p);
        Assert.Equal(["cpu.single"], Assert.Single(BenchStore.CustomProfiles()).Steps.Select(s => s.TestId));
        BenchStore.DeleteProfile("p");
        Assert.Empty(BenchStore.CustomProfiles());
    }

    // ---------- Running ----------

    [Fact]
    public async Task A_run_saves_its_results_and_what_the_sensors_said()
    {
        using var env = new TestEnv();
        var updates = new List<BenchUpdate>();
        // The processor's temperature is never reported; its clock is.
        var s = await Runner(step => { Thread.Sleep(60); return Result(step.TestId, [1, 2, 3]); }, at => new SensorReading { At = at, GpuTempC = 50, CpuMhz = 4000, CoreMhz = [4000, 4100] }).RunAsync("Mine", Profile("cpu.single", "memory.latency"), Pc(), u => { lock (updates) updates.Add(u); }, default);
        Assert.Equal(SessionStatus.Completed, s.Status);
        Assert.Contains(updates, u => u.Progress?.Fraction == 0.5);
        var stored = Assert.Single(BenchStore.All());
        Assert.Equal(("Mine", 2, "Made-up CPU", "600.01"), (stored.Name, stored.Results.Count, stored.Hardware.Cpu, stored.Environment.GpuDrivers["Made-up GPU"]));
        Assert.Equal([1, 2, 3], stored.Results[0].Metrics[0].Samples);
        Assert.Equal(50, stored.Results[0].Sensors["gpuTemp"].Average);
        Assert.False(stored.Results[0].Sensors.ContainsKey("cpuTemp")); // unavailable, not zero
        Assert.Contains(stored.Results[0].Series, x => x.Name.Contains("each hardware thread"));
        BenchStore.Delete(s.Id);
        Assert.Empty(BenchStore.All());
        Assert.Throws<ArgumentException>(() => BenchStore.Delete(@"..\settings"));
    }

    [Fact]
    public async Task Stopping_keeps_what_was_finished()
    {
        using var env = new TestEnv();
        using var cts = new CancellationTokenSource();
        var s = await Runner(step => { if (step.TestId == "cpu.multi") { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); } return Result(step.TestId, [1]); }).RunAsync("x", Profile("cpu.single", "cpu.multi", "memory.latency"), Pc(), _ => { }, cts.Token);
        Assert.Equal(SessionStatus.Cancelled, s.Status);
        Assert.Equal([ResultStatus.Completed, ResultStatus.Cancelled], s.Results.Select(r => r.Status));
        Assert.Equal(2, BenchStore.All().Single().Results.Count);
    }

    [Fact]
    public async Task A_test_that_fails_or_a_sensor_that_breaks_doesnt_end_the_run()
    {
        using var env = new TestEnv();
        var s = await Runner(step => step.TestId == "cpu.single" ? throw new InvalidOperationException("Boom") : Result(step.TestId, [1]), _ => throw new InvalidOperationException("No sensors")).RunAsync("x", Profile("cpu.single", "cpu.multi"), Pc(), _ => { }, default);
        Assert.Equal(SessionStatus.Partial, s.Status);
        Assert.Equal("Boom", s.Results[0].Message);
        Assert.Empty(s.Results[1].Sensors);
        Assert.Equal(SessionStatus.Failed, BenchRunner.Final([new() { Status = ResultStatus.Failed }], 1, false));
    }

    [Fact]
    public void A_session_that_was_cut_off_says_so()
    {
        using var env = new TestEnv();
        var s = Session([1]);
        s.Status = SessionStatus.Running;
        BenchStore.Save(s);
        Assert.Equal(SessionStatus.Interrupted, BenchStore.All().Single().Status);
        Assert.Equal(SessionStatus.Running, BenchStore.All(s.Id).Single().Status);
    }

    [Fact]
    public void Two_benchmarks_cant_run_at_once()
    {
        var name = "AmethystTest" + Guid.NewGuid().ToString("N");
        using (BenchRunner.TakeTurn(name)) Assert.Throws<BenchBusyException>(() => BenchRunner.TakeTurn(name));
        BenchRunner.TakeTurn(name).Dispose();
    }

    /// <summary>A program that isn't a benchmark worker and ends at once stands in for one that crashed.</summary>
    [Fact]
    public async Task A_test_process_that_dies_is_reported_as_failed()
    {
        using var env = new TestEnv();
        var r = await new BenchProcess(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c exit 5").RunAsync(new BenchStep { TestId = "cpu.single" }, _ => { }, default);
        Assert.Equal(ResultStatus.Failed, r.Status);
        Assert.Contains("00000005", r.Message);
    }

    [Fact]
    public void The_worker_refuses_what_it_doesnt_know()
    {
        Assert.Equal(2, BenchProcess.Serve(new StringReader("not json"), TextWriter.Null));
        Assert.Equal(2, BenchProcess.Serve(new StringReader("{\"testId\":\"no.such\"}"), TextWriter.Null));
    }

    [Fact]
    public void The_worker_reports_a_stopped_test_as_cancelled()
    {
        var o = new StringWriter();
        // The end of the input means the app is gone, which stops the test.
        Assert.Equal(0, BenchProcess.Serve(new StringReader("{\"testId\":\"cpu.sustained\",\"seconds\":20}"), o));
        var last = JsonSerializer.Deserialize<WorkerMessage>(o.ToString().TrimEnd().Split('\n')[^1], Json.Compact)!;
        Assert.Equal(ResultStatus.Cancelled, last.Result!.Status);
    }

    // ---------- Processor and memory work ----------

    [Fact]
    public void The_processor_work_has_known_answers()
    {
        var k = new CpuKernels();
        var i = k.Integer();
        Assert.Equal(6542, k.Primes); // primes up to 65,536
        Assert.Equal(i, k.Integer());
        Assert.Equal(k.FloatingPoint(), new CpuKernels().FloatingPoint());
        var table = Enumerable.Range(0, 1024).Select(x => (ulong)x).ToArray();
        CpuKernels.Update(table, 42, 5000);
        Assert.NotEqual(5UL, table[5] ^ table[6] ^ 6);
        CpuKernels.Update(table, 42, 5000);
        Assert.Equal(Enumerable.Range(0, 1024).Select(x => (ulong)x), table);
    }

    [Fact]
    public void A_wrong_answer_is_reported_and_cancelling_works()
    {
        Assert.Throws<BenchWrongResultException>(() => CpuBench.Rate(2, 0.01, _ => () => false, default));
        Assert.Throws<OperationCanceledException>(() => CpuBench.Rate(2, 5, _ => () => true, new CancellationToken(true)));
        Assert.True(CpuBench.Rate(2, 0.01, _ => () => { Thread.Sleep(1); return true; }, default) > 0);
    }

    [Fact]
    public void Compression_gives_back_what_went_in()
    {
        var text = CpuBench.Text(50_000, 1);
        Assert.Equal(text, CpuBench.Text(50_000, 1));
        var packed = new byte[60_000];
        var n = CpuBench.Compress(text, packed);
        Assert.InRange(n, 5_000, 35_000);
        Assert.True(CpuBench.Decompress(packed, n, new byte[50_000], text));
        Assert.False(CpuBench.Decompress(packed, n, new byte[50_000], new byte[50_000]));
    }

    [Fact]
    public unsafe void Memory_work_reads_writes_copies_and_visits_every_line()
    {
        if (!System.Runtime.Intrinsics.Vector256.IsHardwareAccelerated) return;
        const int size = 65536;
        var a = (byte*)System.Runtime.InteropServices.NativeMemory.AlignedAlloc(size * 2, 4096);
        try
        {
            MemoryBench.Write(a, size, 1);
            Assert.Equal(1UL, ((ulong*)a)[size / 8 - 1]);
            Assert.Equal(0UL, MemoryBench.Read(a, size));
            MemoryBench.Copy(a, a + size, size);
            Assert.True(new ReadOnlySpan<byte>(a, size).SequenceEqual(new ReadOnlySpan<byte>(a + size, size)));
            a[100] ^= 4;
            Assert.NotEqual(0UL, MemoryBench.Read(a, size));
            MemoryBench.Link(a, 1024, 3);
            var seen = new HashSet<long>();
            for (byte* p = a; seen.Add(p - a);) p = *(byte**)p;
            Assert.Equal(1024, seen.Count); // one loop through all of them
            Assert.Equal((IntPtr)a, (IntPtr)MemoryBench.Walk(a, 1024));
        }
        finally { System.Runtime.InteropServices.NativeMemory.AlignedFree(a); }
    }

    [Fact]
    public void Cache_sizes_are_added_up_over_chiplets_and_buffers_are_larger()
    {
        byte[] Cache(byte level, uint size) { var b = new byte[56]; BitConverter.GetBytes(2).CopyTo(b, 0); BitConverter.GetBytes(56).CopyTo(b, 4); b[8] = level; BitConverter.GetBytes(size).CopyTo(b, 12); return b; }
        Assert.Equal(64L << 20, MemoryBench.ParseCache([.. Cache(1, 32768), .. Cache(3, 32 << 20), .. Cache(3, 32 << 20)]));
        Assert.Null(MemoryBench.ParseCache([]));
        Assert.Equal(256L << 20, MemoryBench.BufferBytes(32 << 20, 32L << 30));
        Assert.Equal(384L << 20, MemoryBench.BufferBytes(96 << 20, 32L << 30));
        Assert.Equal(256L << 20, MemoryBench.BufferBytes(96 << 20, 1L << 30)); // little memory free
    }

    [Fact]
    public void Slowing_down_under_load_is_measured()
    {
        var r = new BenchResult();
        CpuBench.AddSustained(r, [50, .. Enumerable.Repeat(100.0, 20), .. Enumerable.Repeat(80.0, 20)], "u");
        Assert.Equal(80, r.Metrics.Single(m => m.Key == "kept").Mean);
        Assert.Equal(80, r.Metrics.Single(m => m.Key == "lowest").Mean); // the first second isn't counted
        Assert.Throws<InvalidOperationException>(() => CpuBench.AddSustained(r, [1, 2], "u"));
    }

    // ---------- Storage ----------

    [Fact]
    public void Storage_tests_refuse_drives_they_shouldnt_touch()
    {
        Assert.Null(StorageSafety.Refuse(1L << 30, 100L << 30, 500L << 30, true, DiskHealth.Good));
        Assert.Contains("free space", StorageSafety.Refuse(1L << 30, 20L << 30, 500L << 30, true, DiskHealth.Good));
        Assert.Contains("failing", StorageSafety.Refuse(1L << 30, 100L << 30, 500L << 30, true, DiskHealth.Failing));
        Assert.Contains("read-only", StorageSafety.Refuse(1, 100L << 30, 500L << 30, false, null));
    }

    [Theory]
    [InlineData(@"D:\AmethystBenchmark\amethyst-bench-0123456789abcdef0123456789abcdef.tmp", true)]
    [InlineData(@"D:\AmethystBenchmark\holiday.jpg", false)]
    [InlineData(@"D:\AmethystBenchmark\amethyst-bench-notes.tmp", false)]
    [InlineData(@"D:\Documents\amethyst-bench-0123456789abcdef0123456789abcdef.tmp", false)]
    public void Only_its_own_test_files_are_ever_deleted(string path, bool ours) => Assert.Equal(ours, StorageSafety.IsOurs(path));

    [Fact]
    public void Writes_stay_within_what_was_announced()
    {
        foreach (var id in new[] { "storage.sequential", "storage.random", "storage.blocks" })
        {
            var step = new BenchStep { TestId = id, SizeMb = 1024, Repeats = 2 };
            var drive = new FakeDrive();
            var r = StorageBench.Run(new BenchContext(step, _ => { }, default), Drive, _ => drive);
            Assert.True(drive.Closed); // which deletes the file
            Assert.All(drive.Passes.Where(p => p.Write), p => Assert.InRange(p.MaxBytes, 1, 1L << 30));
            Assert.Equal(StorageSafety.MostWritten(step), (1L << 30) + drive.Passes.Where(p => p.Write).Sum(p => p.MaxBytes));
            Assert.Equal(100, r.Metrics[0].Mean, 6); // 200 MB in 2 s
            Assert.Equal(2, r.Metrics[0].Samples.Count);
        }
        Assert.Equal(0, StorageSafety.MostWritten(new BenchStep { TestId = "cpu.single" }));
    }

    [Fact]
    public void Storage_covers_block_sizes_queue_depths_and_latency()
    {
        var drive = new FakeDrive();
        var blocks = StorageBench.Run(new BenchContext(new BenchStep { TestId = "storage.blocks", Repeats = 1 }, _ => { }, default), Drive, _ => drive);
        Assert.Equal(15, drive.Passes.Select(p => (p.BlockBytes, p.QueueDepth)).Distinct().Count());
        Assert.DoesNotContain(drive.Passes, p => p.Write);
        Assert.Equal(3, blocks.Series.Count);
        var random = StorageBench.Run(new BenchContext(new BenchStep { TestId = "storage.random", Repeats = 1 }, _ => { }, default), Drive, _ => new FakeDrive());
        Assert.Equal(50.5, random.Metrics.Single(m => m.Key == "readQ1Latency").Mean, 6);
        Assert.Equal(200_000_000 / 4096 / 2.0, random.Metrics.Single(m => m.Key == "readQ1Iops").Mean, 0);
        var sustained = StorageBench.Run(new BenchContext(new BenchStep { TestId = "storage.sustained" }, _ => { }, default), Drive, _ => new FakeDrive());
        Assert.Equal(25, sustained.Metrics.Single(m => m.Key == "slowest").Mean, 6);
    }

    [Fact]
    public void A_failing_drive_closes_the_test_file()
    {
        var drive = new FakeDrive { OnRun = _ => throw new IOException("Broken") };
        Assert.Throws<IOException>(() => StorageBench.Run(new BenchContext(new BenchStep { TestId = "storage.random" }, _ => { }, default), Drive, _ => drive));
        Assert.True(drive.Closed);
    }

    [RealHardwareFact]
    public void The_real_test_file_is_new_measured_and_gone_afterwards()
    {
        var folder = Path.Combine(Path.GetTempPath(), "amethyst-tests", Guid.NewGuid().ToString("N"), StorageSafety.FolderName);
        Directory.CreateDirectory(folder);
        var mine = Path.Combine(folder, "holiday.jpg");
        File.WriteAllText(mine, "keep");
        string path;
        using (var f = new TestFile(folder, 16 << 20))
        {
            path = f.Path;
            Assert.Equal(16 << 20, f.Fill(null, default).Bytes);
            Assert.True(f.Run(new(false, true, 4096, 32, 0.2), default).Operations > 32);
            Assert.InRange(f.Run(new(true, true, 4096, 8, 0.2, 1 << 20), default).Bytes, 4096, (1 << 20) + 8 * 4096);
            Assert.ThrowsAny<OperationCanceledException>(() => f.Run(new(false, false, 1 << 20, 8, 5), new CancellationToken(true)));
        }
        Assert.False(File.Exists(path));
        Assert.Equal("keep", File.ReadAllText(mine));
    }

    [RealHardwareFact]
    public void Every_other_engine_runs_for_real()
    {
        foreach (var id in new[] { "cpu.single", "cpu.multi", "cpu.compression", "cpu.memory", "memory.latency", "memory.bandwidth", "system.tasks", "latency.scheduling", "latency.cores" })
        {
            var r = BenchEngines.Run(new BenchStep { TestId = id, Repeats = 1, Seconds = 0.5 }, _ => { }, default);
            Assert.True(r.Status is ResultStatus.Completed or ResultStatus.Unsupported, $"{id}: {r.Message}");
            Assert.All(r.Metrics, m => Assert.All(m.Samples, v => Assert.True(double.IsFinite(v) && v >= 0, $"{id} {m.Key}: {v}")));
        }
    }

    // ---------- Graphics ----------

    [Theory]
    [InlineData(true, 0xB000, false)]
    [InlineData(false, 0, false)]
    [InlineData(false, 0xA100, false)]
    [InlineData(false, 0xB000, true)]
    [InlineData(false, 0xC100, true)]
    public void Graphics_cards_are_checked_before_a_test(bool software, int level, bool works) => Assert.Equal(works, Direct3D.Judge(software, level) == null);

    /// <summary>On Windows' software renderer, which runs on the processor: no graphics card or driver is involved.</summary>
    [Fact]
    public void Every_graphics_test_works_on_the_software_renderer()
    {
        foreach (var id in new[] { "gpu.render", "gpu.compute", "gpu.memory", "gpu.frames" })
        {
            using var d = new Direct3D(null);
            var x = new BenchContext(new BenchStep { TestId = id, Repeats = 1, Seconds = 0.5 }, _ => { }, default);
            var r = GpuBench.Run(x, d, "Software", new GpuWork(64, 64, 1 << 20, 2, 2, 100, 0.002));
            Assert.NotEmpty(r.Metrics);
            Assert.All(r.Metrics, m => Assert.All(m.Samples, v => Assert.True(v > 0, $"{id} {m.Key}: {v}")));
        }
    }

    // ---------- Games ----------

    [Fact]
    public void Lows_are_the_average_of_the_slowest_frames()
    {
        // 990 frames of 10 ms and 10 of 50 ms.
        var ms = Enumerable.Repeat(10.0, 990).Concat(Enumerable.Repeat(50.0, 10)).ToList();
        var s = FrameStats.From(ms);
        Assert.Equal(1000 / 10.4, s.AverageFps, 6);
        Assert.Equal(20, s.Low1Fps!.Value, 6);
        Assert.Equal(20, s.Low01Fps!.Value, 6);
        Assert.Equal(10, s.MedianMs);
        Assert.Null(FrameStats.From([.. Enumerable.Repeat(10.0, 999)]).Low01Fps); // too few frames
        Assert.Null(FrameStats.From([.. Enumerable.Repeat(10.0, 99)]).Low1Fps);
        Assert.Throws<InvalidDataException>(() => FrameStats.From([10]));
    }

    [Fact]
    public void Stutters_stand_out_from_the_frames_around_them()
    {
        var ms = Enumerable.Repeat(7.0, 200).ToList();
        ms[100] = 40;
        ms[150] = 13; // not twice as long and not 8 ms more
        var s = Assert.Single(FrameStats.FindStutters(ms));
        Assert.Equal((40, 7), (s.Milliseconds, s.UsualMilliseconds));
        Assert.Equal((100 * 7 + 40) / 1000.0, s.AtSeconds, 6);
        Assert.Empty(FrameStats.FindStutters([.. Enumerable.Repeat(33.3, 100)])); // slow, but even
    }

    [Fact]
    public void Captures_from_presentmon_and_others_are_read()
    {
        var c = CaptureFile.ReadCsv(new StringReader("Application,ProcessID,SwapChainAddress,PresentRuntime,PresentMode,MsBetweenPresents,GPUUtilization\ngame.exe,1,0x1,DXGI,Flip,NA,90\ngame.exe,1,0x1,DXGI,Flip,10.5,95\ngame.exe,1,0x1,DXGI,Flip,11.5,97\nchat.exe,2,0x2,DXGI,Flip,16,NA\n"));
        Assert.Equal("game.exe", c.Application);
        Assert.Equal([10.5, 11.5], c.FrameMs);
        Assert.Equal(96, c.Sensors["gpuLoad"].Average);
        Assert.Contains("1 frames", c.Details["Left out"]);
        Assert.Equal([16.0, 17.0], CaptureFile.ReadCsv(new StringReader("// made by something\nTime;FrameTime (ms)\n0;16,0\n1;17,0")).FrameMs);
        Assert.Equal([5.0, 6.0], CaptureFile.ReadJson("{\"Info\":{\"ProcessName\":\"g.exe\"},\"Runs\":[{\"CaptureData\":{\"MsBetweenPresents\":[5,6]}}]}").FrameMs);
        Assert.Throws<InvalidDataException>(() => CaptureFile.ReadCsv(new StringReader("a,b\n1,2")));
        Assert.Throws<InvalidDataException>(() => CaptureFile.ReadJson("{}"));
        Assert.Throws<InvalidDataException>(() => CaptureFile.ReadJson("[1]"));
        Assert.Equal(["a,b", "c\"d", ""], CaptureFile.Split("\"a,b\",\"c\"\"d\",", ','));
    }

    [Fact]
    public void A_capture_becomes_a_session_with_its_frames()
    {
        using var env = new TestEnv();
        var s = BenchRunner.FromCapture(new FrameCapture { Application = "game.exe", Source = "PresentMon", FrameMs = [10, 12, 11] }, "Game", Pc(), [], recordedHere: true);
        var r = BenchStore.All().Single().Results[0];
        Assert.Contains("Unavailable", r.Details["1% low"]);
        Assert.DoesNotContain(r.Metrics, m => m.Key == "low1");
        Assert.Equal([10, 12, 11], BenchStore.LoadFrames(r.FramesFile!)!);
        BenchStore.Delete(s.Id);
        Assert.Null(BenchStore.LoadFrames(r.FramesFile!));
    }

    [Fact]
    public void Presentmon_gets_only_arguments_amethyst_made()
    {
        Assert.Contains("--process_id 7 --output_file \"C:\\x.csv\" --delay 5 --timed 60 ", PresentMonCapture.Arguments(7, 60, 5, @"C:\x.csv"));
        Assert.Throws<ArgumentException>(() => PresentMonCapture.FileFor(@"..\..\x", ".csv"));
    }

    // ---------- Sensors and conditions ----------

    [Fact]
    public void Missing_sensors_stay_missing()
    {
        var d = SensorNames.Summarise([new SensorReading { CpuLoad = 10 }, new SensorReading { CpuLoad = 30, GpuWatts = 200 }]);
        Assert.Equal(new SensorStat(20, 10, 30, 2), d["cpuLoad"]);
        Assert.Equal(1, d["gpuPower"].Count);
        Assert.Equal(2, d.Count);
        Assert.Null(WindowsSensors.PackageWatts([]));
        Assert.Null(WindowsSensors.PackageWatts([("RAPL_Package0_PKG", 0)]));
        Assert.Equal(88, WindowsSensors.PackageWatts([("RAPL_Package0_PKG", 88_000), ("RAPL_Package0_DRAM", 5000)]));
        var thin = SensorNames.Thin(Enumerable.Range(0, 1000).Select(i => new SensorReading { At = i }).ToList(), 100);
        Assert.Equal((100, 999), (thin.Count, thin[^1].At));
    }

    [Fact]
    public void Busy_hot_or_differently_set_up_pcs_get_a_warning()
    {
        List<string> Warn(List<PreflightCheck> l) => l.Where(c => c.Level == PreflightLevel.Warning).Select(c => c.Key).ToList();
        var quiet = BenchConditions.Judge([new SensorReading { CpuLoad = 3, GpuLoad = 1, GpuTempC = 40, MemoryPercent = 30 }], Pc().Environment, false, false, null);
        Assert.Empty(Warn(quiet));
        Assert.Equal(PreflightLevel.Unknown, quiet.Single(c => c.Key == "cpuHeat").Level); // said openly
        var env = Pc(plan: "Power saver").Environment;
        env.OnBattery = true; env.UptimeMinutes = 2;
        Assert.Equal(["cpu", "gpu", "memory", "gpuHeat", "battery", "power", "uptime", "fullscreen"], Warn(BenchConditions.Judge([new SensorReading { CpuLoad = 40, GpuLoad = 50, GpuTempC = 85, MemoryPercent = 95 }], env, null, true, Session([1]))));
        Assert.Equal(PreflightLevel.Unknown, BenchConditions.Judge([], env, null, false, null).Single(c => c.Key == "cpu").Level);
    }

    // ---------- Export and sharing ----------

    [Fact]
    public void Csv_has_every_value_and_no_formulas()
    {
        var s = Session([1.5, 2.5]);
        s.Name = "=HYPERLINK(\"x\")";
        s.Results.Add(new BenchResult { TestId = "gpu.render", Title = "Rendering", Status = ResultStatus.Unsupported, Message = "No card" });
        var lines = BenchExport.Csv([s]).Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.StartsWith("\"'=HYPERLINK(\"\"x\"\")\"", lines[1]);
        Assert.EndsWith(",2,0.707107,35.355339,2,1.5 2.5", lines[1]);
        Assert.Contains("No card", lines[2]);
        Assert.All(lines, l => Assert.Equal(CaptureFile.Split(lines[0], ',').Count, CaptureFile.Split(l, ',').Count));
        Assert.Equal("-5.2", BenchExport.Field("-5.2"));
        Assert.Contains("2,0.03,20", BenchExport.FramesCsv([10, 20]));
    }

    [Fact]
    public void Json_comes_back_as_an_imported_session()
    {
        using var env = new TestEnv();
        var s = Session([1, 2, 3]);
        var file = Path.Combine(env.DataDir, "x.json");
        File.WriteAllText(file, BenchExport.ToJson(s));
        var back = BenchStore.Import(file);
        Assert.NotEqual(s.Id, back.Id);
        Assert.Equal("imported", back.Origin);
        Assert.Equal([1, 2, 3], back.Results[0].Metrics[0].Samples);
        foreach (var bad in new[] { "{}", "nonsense", "{\"schema\":1,\"benchVersion\":\"1\",\"results\":[null]}", "{\"schema\":1,\"benchVersion\":\"1\",\"results\":[{\"testId\":\"cpu.single\",\"metrics\":null}]}" })
        {
            File.WriteAllText(file, bad);
            Assert.Throws<InvalidDataException>(() => BenchStore.Import(file));
        }
    }

    [Fact]
    public void Reports_escape_what_they_show()
    {
        var s = Session([1, 2, 3]);
        s.Name = "<script>alert(1)</script>";
        Assert.DoesNotContain("<script>", BenchExport.Report(s));
        var c = BenchExport.Report(BenchCompare.Compare([s], [Session([5, 6, 7])]), s.Name);
        Assert.DoesNotContain("<script>", c);
        Assert.Contains("Metric", c);
    }

    [Fact]
    public void Sharing_needs_complete_results_and_leaves_private_things_out()
    {
        var s = Session([1, 2, 3]);
        s.Notes = "secret";
        s.Results.Add(new BenchResult { TestId = BenchCatalog.GameCapture, Category = BenchCategory.Gaming, Status = ResultStatus.Completed, Config = { ["Game"] = "private.exe" } });
        var json = BenchExport.ToJson(BenchExport.ForSharing(s));
        Assert.DoesNotContain("secret", json);
        Assert.DoesNotContain("private.exe", json);
        Assert.Contains("Made-up CPU", json);
        s.Environment.PowerPlan = "";
        s.Status = SessionStatus.Partial;
        Assert.Equal(2, BenchExport.MissingForSharing(s).Count);
        Assert.Throws<InvalidOperationException>(() => BenchExport.ForSharing(s));
    }

    [Fact]
    public void A_comparison_carries_on_after_a_restart()
    {
        using var env = new TestEnv();
        BenchStore.SaveExperiment(new BenchExperiment { Id = "e", Name = "HAGS off", Created = DateTime.Now, Steps = [new() { TestId = "cpu.single" }] });
        BenchStore.AddToExperiment("e", "one", after: false);
        BenchStore.AddToExperiment("e", "two", after: true);
        var e = Assert.Single(BenchStore.Experiments());
        Assert.Equal(["one"], e.Before);
        Assert.Equal(["two"], e.After);
        BenchStore.DeleteExperiment("e");
        Assert.Empty(BenchStore.Experiments());
    }
}
