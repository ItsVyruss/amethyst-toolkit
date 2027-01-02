using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

public enum BenchVerdict
{
    /// <summary>Three or more sessions on each side agree.</summary>
    Improved, Degraded,
    /// <summary>Repeats within fewer sessions agree. Conditions may have differed between the sessions, so it isn't settled.</summary>
    LikelyImproved, LikelyDegraded,
    /// <summary>Any difference is shown to be smaller than what counts as real.</summary>
    NoRealChange,
    /// <summary>The measurements vary too much, or are too few, to tell.</summary>
    Inconclusive,
    NotComparable,
    /// <summary>A reading such as a temperature, shown without judging it.</summary>
    Information,
}

/// <param name="Percent">Null when the first value is zero.</param>
/// <param name="Low">Lower end of the confidence interval for the change, in percent. Null when there are too few values.</param>
public sealed record MetricComparison(BenchCategory Category, string TestId, string Test, string Key, string Label, string Unit, MetricBetter Better, bool Primary,
    IReadOnlyList<double> Before, IReadOnlyList<double> After, double? Percent, double? Low, double? High, BenchVerdict Verdict, string Why)
{
    public double BeforeMean => BenchStats.Mean(Before);
    public double AfterMean => BenchStats.Mean(After);
    public double Difference => AfterMean - BeforeMean;
}

/// <param name="Blocks">True when it makes the whole comparison meaningless, false when it only needs keeping in mind.</param>
public sealed record CompareIssue(bool Blocks, string Text);

public sealed record ConfigDifference(string Name, string Before, string After);

public sealed class BenchComparison
{
    public List<BenchSession> Before { get; init; } = [];
    public List<BenchSession> After { get; init; } = [];
    public List<CompareIssue> Issues { get; init; } = [];
    public List<MetricComparison> Metrics { get; init; } = [];
    public List<ConfigDifference> Changes { get; init; } = [];
    public string Headline { get; init; } = "";
    public string Explanation { get; init; } = "";
    public bool Comparable => !Issues.Any(i => i.Blocks);
}

/// <summary>
/// Decides what two groups of sessions say about a change. It's made to err towards "can't tell": a difference counts only if it is
/// larger than the test's known noise and the repeats rule out chance.
/// </summary>
public static class BenchCompare
{
    public const int MinSamples = 3;

    /// <param name="bySession">Each value is the average of a whole session, rather than one repeat within a session.</param>
    public static (BenchVerdict Verdict, double? Low, double? High, string Why) Judge(IReadOnlyList<double> before, IReadOnlyList<double> after, MetricBetter better, double noisePercent, bool bySession)
    {
        if (before.Count < MinSamples || after.Count < MinSamples)
            return (BenchVerdict.Inconclusive, null, null, $"Too few measurements ({before.Count} before, {after.Count} after). At least {MinSamples} on each side are needed.");
        var mean = Math.Abs(BenchStats.Mean(before));
        if (mean == 0 || !double.IsFinite(mean)) return (BenchVerdict.Inconclusive, null, null, "The first value is zero, so a percentage has no meaning.");
        // Repeats in one session share their conditions and so look steadier than the PC is from day to day. They have to be more certain.
        var (low, high) = BenchStats.DifferenceInterval(before, after, bySession ? 0.95 : 0.99);
        var percent = (Low: 100 * low / mean, High: 100 * high / mean);
        var change = 100 * (BenchStats.Mean(after) - BenchStats.Mean(before)) / mean;
        (BenchVerdict, double?, double?, string) Say(BenchVerdict v, string why) => (v, percent.Low, percent.High, why);
        if (percent.Low >= -noisePercent && percent.High <= noisePercent)
            return Say(BenchVerdict.NoRealChange, $"Any difference is below {noisePercent:0.#}%, the smallest this test is trusted to show.");
        if ((percent.Low > 0 || percent.High < 0) && Math.Abs(change) > noisePercent)
        {
            if (better == MetricBetter.Neither) return Say(BenchVerdict.Information, "");
            var good = change > 0 == (better == MetricBetter.Higher);
            return bySession
                ? Say(good ? BenchVerdict.Improved : BenchVerdict.Degraded, $"{before.Count} sessions before and {after.Count} after agree.")
                : Say(good ? BenchVerdict.LikelyImproved : BenchVerdict.LikelyDegraded, $"The repeats agree, but {MinSamples} sessions on each side are needed to rule out a good or bad moment.");
        }
        return Say(BenchVerdict.Inconclusive, percent.Low > 0 || percent.High < 0 ? $"The difference is within the {noisePercent:0.#}% this test varies by itself." : "The measurements vary too much to tell a change from chance.");
    }

    /// <summary>What keeps two sessions from being comparable, and what may explain a difference besides the change being tested.</summary>
    public static List<CompareIssue> Issues(BenchSession a, BenchSession b)
    {
        var list = new List<CompareIssue>();
        void Check(bool same, bool blocks, string text) { if (!same) list.Add(new(blocks, text)); }
        BenchHardware x = a.Hardware, y = b.Hardware;
        Check(x.Cpu == y.Cpu && x.Cores == y.Cores && x.Threads == y.Threads, true, $"The processor is different: {x.Cpu} ({x.Cores} cores, {x.Threads} threads) and {y.Cpu} ({y.Cores} cores, {y.Threads} threads).");
        Check(x.Gpus.Order().SequenceEqual(y.Gpus.Order()), true, $"The graphics card is different: {List(x.Gpus)} and {List(y.Gpus)}.");
        Check(x.MemoryBytes == y.MemoryBytes, true, "The amount of memory is different.");
        Check(x.Motherboard == y.Motherboard, true, $"The motherboard is different: {Or(x.Motherboard)} and {Or(y.Motherboard)}.");
        Check(a.Origin == b.Origin, false, "One of the sessions was imported and may come from another PC.");
        Check(a.BenchVersion == b.BenchVersion, false, $"They were made with different versions of the benchmark suite ({a.BenchVersion} and {b.BenchVersion}). Only tests that didn't change are compared.");
        // Changing these can be the very thing that is tested, so they are pointed out but don't stop it.
        Check(x.MemoryMts == y.MemoryMts, false, $"Memory ran at {x.MemoryMts?.ToString() ?? "an unknown"} and {y.MemoryMts?.ToString() ?? "an unknown"} MT/s.");
        Check(x.Bios == y.Bios, false, $"The BIOS version is different: {Or(x.Bios)} and {Or(y.Bios)}.");
        BenchEnvironment e = a.Environment, f = b.Environment;
        foreach (var gpu in e.GpuDrivers.Keys.Intersect(f.GpuDrivers.Keys)) Check(e.GpuDrivers[gpu] == f.GpuDrivers[gpu], false, $"The driver of {gpu} changed from {e.GpuDrivers[gpu]} to {f.GpuDrivers[gpu]}.");
        Check(e.PowerPlan == f.PowerPlan, false, $"The power plan is different: {Or(e.PowerPlan)} and {Or(f.PowerPlan)}. Unless that is what you are testing, set the same one and run again.");
        Check(e.OnBattery == f.OnBattery, false, "One session ran on battery and the other didn't. That alone can change most results.");
        Check(e.Windows == f.Windows, false, $"Windows was updated in between: {e.Windows} and {f.Windows}.");
        Check(e.Displays.SequenceEqual(f.Displays), false, "The displays, their resolution or their refresh rate are different.");
        Check(e.UptimeMinutes < 10 == f.UptimeMinutes < 10, false, "One session ran within ten minutes of starting Windows, the other later.");
        foreach (var s in new[] { a, b })
            foreach (var p in s.Preflight.Where(p => p.Level == PreflightLevel.Warning && p.Key is not ("power" or "uptime")))
                list.Add(new(false, $"{s.Name}, {s.Started:g}: {p.Detail}"));
        return list;
    }

    private static string Or(string s) => s.Length > 0 ? s : "not known";
    private static string List(List<string> l) => l.Count > 0 ? string.Join(" + ", l) : "none";

    public static BenchComparison Compare(IReadOnlyList<BenchSession> before, IReadOnlyList<BenchSession> after)
    {
        if (before.Count == 0 || after.Count == 0) throw new ArgumentException("Both sides need a session.");
        // Every session is held against the first one before the change.
        var reference = before[0];
        var issues = before.Skip(1).Concat(after).SelectMany(s => Issues(reference, s)).Distinct().OrderByDescending(i => i.Blocks).ToList();
        if (before.Any(b => after.Any(a => a.Id == b.Id))) issues.Insert(0, new(true, "The same session is on both sides."));
        var blocked = issues.Any(i => i.Blocks);

        var metrics = new List<MetricComparison>();
        foreach (var test in before.Concat(after).SelectMany(s => s.Results).GroupBy(r => r.TestId).OrderBy(g => Order(g.Key)))
        {
            List<BenchResult> Good(IReadOnlyList<BenchSession> side) => side.SelectMany(s => s.Results).Where(r => r.TestId == test.Key && r.Status == ResultStatus.Completed).ToList();
            List<BenchResult> b = Good(before), a = Good(after);
            if (b.Count == 0 || a.Count == 0) continue;
            var different = b.Concat(a).Select(r => r.ConfigKey).Distinct().Count() > 1;
            var noise = BenchCatalog.Find(test.Key)?.NoisePercent ?? 5;
            foreach (var m in b[0].Metrics)
            {
                List<BenchMetric> Same(List<BenchResult> side) => side.Select(r => r.Metrics.FirstOrDefault(x => x.Key == m.Key && x.Unit == m.Unit)).OfType<BenchMetric>().ToList();
                List<BenchMetric> mb = Same(b), ma = Same(a);
                if (ma.Count == 0) continue;
                var bySession = mb.Count >= MinSamples && ma.Count >= MinSamples;
                List<double> Values(List<BenchMetric> side) => bySession ? side.Select(x => x.Mean).ToList() : side.SelectMany(x => x.Samples).ToList();
                List<double> vb = Values(mb), va = Values(ma);
                var percent = BenchStats.PercentChange(BenchStats.Mean(vb), BenchStats.Mean(va));
                MetricComparison Row(BenchVerdict v, double? low, double? high, string why) =>
                    new(test.First().Category, test.Key, b[0].Title, m.Key, m.Label, m.Unit, m.Better, m.Primary, vb, va, percent, low, high, v, why);
                if (blocked) metrics.Add(Row(BenchVerdict.NotComparable, null, null, "The PCs or sessions can't be compared."));
                else if (different) metrics.Add(Row(BenchVerdict.NotComparable, null, null, "The test ran with different settings or in a different version: " + WhatDiffers(b.Concat(a))));
                else if (m.Source == MetricSource.Estimated || m.Better == MetricBetter.Neither) metrics.Add(Row(BenchVerdict.Information, null, null, m.Source == MetricSource.Estimated ? "Estimated, not measured." : ""));
                else { var (v, low, high, why) = Judge(vb, va, m.Better, noise, bySession); metrics.Add(Row(v, low, high, why)); }
            }
            // Temperatures, power and clocks while the test ran.
            foreach (var key in SensorNames.All.Where(k => b.Any(r => r.Sensors.ContainsKey(k.Key)) && a.Any(r => r.Sensors.ContainsKey(k.Key))))
            {
                List<double> Of(List<BenchResult> side) => side.Where(r => r.Sensors.ContainsKey(key.Key)).Select(r => r.Sensors[key.Key].Average).ToList();
                List<double> sb = Of(b), sa = Of(a);
                metrics.Add(new(test.First().Category, test.Key, b[0].Title, "sensor." + key.Key, key.Title + ", average", key.Unit, MetricBetter.Neither, false, sb, sa,
                    BenchStats.PercentChange(BenchStats.Mean(sb), BenchStats.Mean(sa)), null, null, blocked || different ? BenchVerdict.NotComparable : BenchVerdict.Information, ""));
            }
        }
        var (headline, explanation) = Summarise(metrics, blocked);
        return new BenchComparison { Before = [.. before], After = [.. after], Issues = issues, Metrics = metrics, Changes = Changes(before, after), Headline = headline, Explanation = explanation };
    }

    private static int Order(string test) => BenchCatalog.Tests.ToList().FindIndex(t => t.Id == test) is var i && i < 0 ? int.MaxValue : i;

    private static string WhatDiffers(IEnumerable<BenchResult> results)
    {
        var list = results.ToList();
        if (list.Select(r => r.EngineVersion).Distinct().Count() > 1) return "the test itself changed.";
        return string.Join(", ", list.SelectMany(r => r.Config.Keys).Distinct().Where(k => list.Select(r => r.Config.GetValueOrDefault(k, "")).Distinct().Count() > 1)) + ".";
    }

    internal static (string Headline, string Explanation) Summarise(IReadOnlyList<MetricComparison> metrics, bool blocked)
    {
        if (blocked) return ("Not comparable", "These sessions weren't made under conditions that can be compared. The values are shown without a conclusion.");
        var main = metrics.Where(m => m.Primary && m.Verdict != BenchVerdict.Information).ToList();
        if (main.Count == 0) return ("Nothing to compare", "The sessions have no test in common that finished.");
        int N(params BenchVerdict[] v) => main.Count(m => v.Contains(m.Verdict));
        int up = N(BenchVerdict.Improved), down = N(BenchVerdict.Degraded), maybeUp = N(BenchVerdict.LikelyImproved), maybeDown = N(BenchVerdict.LikelyDegraded);
        var counts = string.Join(", ", new[]
        {
            (up, "improved"), (maybeUp, "probably improved"), (down, "got worse"), (maybeDown, "probably got worse"), (N(BenchVerdict.NoRealChange), "too small to call"),
            (N(BenchVerdict.Inconclusive), "can't be told"), (N(BenchVerdict.NotComparable), "not comparable"),
        }.Where(x => x.Item1 > 0).Select(x => $"{x.Item1} {x.Item2}"));
        var of = $"Of {main.Count} main result{(main.Count == 1 ? "" : "s")}: {counts}.";
        const string repeat = " Take at least three sessions on each side to confirm it.";
        if (up + maybeUp > 0 && down + maybeDown > 0) return ("Better in some tests, worse in others", of + (up == 0 || down == 0 ? repeat : ""));
        if (up > 0) return ("Improved", of);
        if (down > 0) return ("Got worse", of);
        if (maybeUp > 0) return ("Probably improved", of + repeat);
        if (maybeDown > 0) return ("Probably got worse", of + repeat);
        return N(BenchVerdict.Inconclusive) == 0 && N(BenchVerdict.NoRealChange) > 0 ? ("Too small to call", of) : ("Inconclusive", of + " This doesn't show that the change helped, nor that it did nothing.");
    }

    /// <summary>Tweaks and settings that are the same within each side and different between the two.</summary>
    private static List<ConfigDifference> Changes(IReadOnlyList<BenchSession> before, IReadOnlyList<BenchSession> after)
    {
        static string Of(IReadOnlyList<BenchSession> side, string key) => string.Join(" / ", side.Select(s => s.Optimizations.GetValueOrDefault(key, "Not recorded")).Distinct());
        return before.Concat(after).SelectMany(s => s.Optimizations.Keys).Distinct().Order(StringComparer.CurrentCultureIgnoreCase)
            .Select(k => new ConfigDifference(k, Of(before, k), Of(after, k))).Where(d => d.Before != d.After).ToList();
    }

    public static string VerdictText(BenchVerdict v) => v switch
    {
        BenchVerdict.Improved => "Improved", BenchVerdict.Degraded => "Got worse", BenchVerdict.LikelyImproved => "Probably improved", BenchVerdict.LikelyDegraded => "Probably got worse",
        BenchVerdict.NoRealChange => "Too small to call", BenchVerdict.Inconclusive => "Inconclusive", BenchVerdict.NotComparable => "Not comparable", _ => "",
    };

    /// <summary>A number with its unit, with about three significant digits.</summary>
    public static string Format(double v, string unit)
    {
        if (!double.IsFinite(v)) return "Unavailable";
        var a = Math.Abs(v);
        var text = a >= 1000 ? v.ToString("#,0") : a >= 100 ? v.ToString("0") : a >= 10 ? v.ToString("0.0") : a >= 0.01 || a == 0 ? v.ToString("0.##") : v.ToString("0.####");
        return unit.Length == 0 ? text : unit == "%" ? text + "%" : $"{text} {unit}";
    }
}
