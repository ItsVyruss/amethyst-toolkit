using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Benchmark;

/// <summary>CSV, JSON and report files, and what would be shared with others.</summary>
public static class BenchExport
{
    private static string N(double v) => double.IsFinite(v) ? v.ToString("0.######", CultureInfo.InvariantCulture) : "";

    /// <summary>
    /// One CSV field. Text that a spreadsheet would take for a formula gets an apostrophe in front, as names and notes can come from
    /// an imported file.
    /// </summary>
    internal static string Field(string s)
    {
        if (s.Length > 0 && "=+-@\t\r".Contains(s[0]) && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) s = "'" + s;
        return s.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    private static void Line(StringBuilder sb, params string[] fields) => sb.Append(string.Join(',', fields.Select(Field))).Append("\r\n");

    /// <summary>One line per metric, with the averages and every repeat.</summary>
    public static string Csv(IEnumerable<BenchSession> sessions)
    {
        var sb = new StringBuilder();
        Line(sb, "Session", "Started", "Session status", "Suite version", "CPU", "GPU", "GPU driver", "Memory", "Windows", "Power plan", "Category", "Test", "Test version", "Test status", "Settings", "Metric", "Unit", "Better", "Source", "Average", "Standard deviation", "Variation %", "Repeats", "Values");
        foreach (var s in sessions)
            foreach (var r in s.Results)
            {
                string[] head = [s.Name, s.Started.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), s.Status.ToString(), s.BenchVersion, s.Hardware.Cpu, string.Join(" + ", s.Hardware.Gpus), string.Join(" + ", s.Environment.GpuDrivers.Values), s.Hardware.Memory,
                    s.Environment.Windows, s.Environment.PowerPlan, r.Category.ToString(), r.Title, r.EngineVersion.ToString(CultureInfo.InvariantCulture), r.Status.ToString(), string.Join("; ", r.Config.Select(c => $"{c.Key}: {c.Value}"))];
                // A test without a result is still listed, with the reason in place of a value.
                if (r.Metrics.Count == 0) Line(sb, [.. head, r.Message, "", "", "", "", "", "", "", ""]);
                foreach (var m in r.Metrics)
                    Line(sb, [.. head, m.Label, m.Unit, m.Better.ToString(), m.Source.ToString(), N(m.Mean), m.Samples.Count > 1 ? N(m.StdDev) : "", m.Variation is { } v ? N(v) : "", m.Samples.Count.ToString(CultureInfo.InvariantCulture), string.Join(" ", m.Samples.Select(N))]);
                foreach (var (key, stat) in r.Sensors)
                    if (SensorNames.Find(key) is { } n) Line(sb, [.. head, n.Title + " (sensor)", n.Unit, "", "Measured", N(stat.Average), "", "", stat.Count.ToString(CultureInfo.InvariantCulture), $"{N(stat.Min)} to {N(stat.Max)}"]);
            }
        return sb.ToString();
    }

    public static string FramesCsv(IReadOnlyList<double> ms)
    {
        var sb = new StringBuilder("Frame,TimeInSeconds,MsBetweenPresents\r\n");
        double at = 0;
        for (var i = 0; i < ms.Count; i++) { at += ms[i]; sb.Append(CultureInfo.InvariantCulture, $"{i + 1},{at / 1000:0.#####},{ms[i]:0.####}\r\n"); }
        return sb.ToString();
    }

    public static string ToJson(BenchSession s) => JsonSerializer.Serialize(s, Json.Options);

    // ---------- Sharing ----------

    /// <summary>What a result has to say about itself before others can compare with it. Empty when it's all there.</summary>
    public static List<string> MissingForSharing(BenchSession s)
    {
        var missing = new List<string>();
        void Need(bool there, string what) { if (!there) missing.Add(what); }
        Need(s.Origin == "local", "a session measured on this PC");
        Need(s.Status == SessionStatus.Completed, "a session that finished completely");
        Need(s.BenchVersion.Length > 0, "the benchmark version");
        Need(s.Hardware.Cpu.Length > 0 && s.Hardware.MemoryBytes > 0, "the hardware model");
        Need(!s.Results.Any(r => r.Category == BenchCategory.Gpu) || s.Hardware.Gpus.Count > 0 && s.Environment.GpuDrivers.Values.Any(d => d.Length > 0), "the graphics card and its driver version");
        Need(s.Environment.Windows.Length > 0 && s.Environment.PowerPlan.Length > 0, "the Windows version and power plan");
        Need(s.Results.Any(r => r.Status == ResultStatus.Completed) && s.Results.Where(r => r.Status == ResultStatus.Completed).All(r => r.Config.Count > 0), "the settings of each test");
        return missing;
    }

    /// <summary>
    /// A copy to give to others: without your name for it, your notes, your list of tweaks or which game was recorded. Amethyst
    /// sends it nowhere; it's a file.
    /// </summary>
    public static BenchSession ForSharing(BenchSession s)
    {
        if (MissingForSharing(s) is { Count: > 0 } m) throw new InvalidOperationException("It can't be shared yet. It lacks " + string.Join(", ", m) + ".");
        var c = JsonSerializer.Deserialize<BenchSession>(ToJson(s), Json.Options)!;
        c.Name = "Shared result";
        c.Notes = c.ProfileId = "";
        c.Optimizations = [];
        c.Readings = [];
        c.Results.RemoveAll(r => r.Category == BenchCategory.Gaming);
        return c;
    }

    // ---------- Reports ----------

    private static string H(string s) => WebUtility.HtmlEncode(s);

    private const string Style = """
        body{background:#0e0d12;color:#d8d5e0;font:14px/1.5 "Segoe UI",sans-serif;margin:0 auto;max-width:1000px;padding:32px 24px}
        h1,h2{color:#f2f0f7;font-weight:600}h1{font-size:22px;margin:0}h2{font-size:16px;margin:32px 0 8px}
        .muted{color:#918d9f}table{border-collapse:collapse;width:100%}td{white-space:pre-line}td,th{border-bottom:1px solid #282434;padding:7px 12px 7px 0;text-align:left;vertical-align:top}
        th{color:#918d9f;font-weight:400}td.n,th.n{text-align:right;white-space:nowrap}.ok{color:#45b482}.warn{color:#d6a548}
        .box{background:#15131b;border:1px solid #282434;border-radius:6px;padding:14px 18px;margin:16px 0}
        @media print{body{background:#fff;color:#222}h1,h2{color:#000}.box{background:#fff}}
        """;

    private static string Page(string title, string body) =>
        $"<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>{H(title)}</title><style>{Style}</style></head><body>{body}<p class=\"muted\">Made by Amethyst Toolkit {H(AppInfo.Version)}, benchmark suite {BenchCatalog.SuiteVersion}. Synthetic results compare a PC with itself under the same conditions. They don't predict frame rates in games.</p></body></html>";

    private static void Facts(StringBuilder sb, IEnumerable<(string, string)> rows)
    {
        sb.Append("<table>");
        foreach (var (k, v) in rows.Where(r => r.Item2.Length > 0)) sb.Append($"<tr><th style=\"width:180px\">{H(k)}</th><td>{H(v)}</td></tr>");
        sb.Append("</table>");
    }

    public static IEnumerable<(string Label, string Value)> About(BenchSession s) =>
    [
        ("Processor", $"{s.Hardware.Cpu} ({s.Hardware.Cores} cores, {s.Hardware.Threads} threads)"),
        ("Graphics", string.Join("\n", s.Hardware.Gpus.Select(g => s.Environment.GpuDrivers.GetValueOrDefault(g) is { Length: > 0 } d ? $"{g}, driver {d}" : g))),
        ("Memory", s.Hardware.Memory), ("Storage", string.Join("\n", s.Hardware.Storage)), ("Motherboard", s.Hardware.Motherboard), ("BIOS", s.Hardware.Bios),
        ("Windows", s.Environment.Windows), ("Power", s.Environment.PowerPlan + (s.Environment.OnBattery == true ? ", on battery" : "")), ("Displays", string.Join("\n", s.Environment.Displays)),
        ("Benchmark suite", $"{s.BenchVersion}, Amethyst Toolkit {s.AppVersion}, {s.Environment.Runtime}"),
    ];

    public static string Report(BenchSession s)
    {
        var sb = new StringBuilder();
        sb.Append($"<h1>{H(s.Name)}</h1><p class=\"muted\">{H(s.Started.ToString("f"))}, {H(s.ProfileName)}, {H(StatusText(s.Status))}</p>");
        if (s.Notes.Length > 0) sb.Append($"<div class=\"box\">{H(s.Notes)}</div>");
        Facts(sb, About(s));
        foreach (var p in s.Preflight.Where(p => p.Level == PreflightLevel.Warning)) sb.Append($"<div class=\"box warn\">{H(p.Detail)}</div>");
        foreach (var r in s.Results)
        {
            sb.Append($"<h2>{H(BenchCatalog.CategoryTitle(r.Category))}: {H(r.Title)}</h2><p class=\"muted\">{H(BenchCatalog.Find(r.TestId)?.Method ?? "")}</p>");
            if (r.Status != ResultStatus.Completed || r.Message.Length > 0) sb.Append($"<p class=\"warn\">{H(r.Status.ToString())}. {H(r.Message)}</p>");
            if (r.Metrics.Count > 0)
            {
                sb.Append("<table><tr><th>Result</th><th class=\"n\">Average</th><th class=\"n\">Variation</th><th class=\"n\">Repeats</th></tr>");
                foreach (var m in r.Metrics)
                    sb.Append($"<tr><td>{H(m.Label)}{(m.Source == MetricSource.Estimated ? " (estimated)" : "")}</td><td class=\"n\">{H(BenchCompare.Format(m.Mean, m.Unit))}</td><td class=\"n\">{(m.Variation is { } v ? $"±{v:0.0}%" : "")}</td><td class=\"n\">{m.Samples.Count}</td></tr>");
                sb.Append("</table>");
            }
            if (r.Sensors.Count > 0) sb.Append($"<p class=\"muted\">{H(string.Join("; ", r.Sensors.Where(x => SensorNames.Find(x.Key) != null).Select(x => $"{SensorNames.Find(x.Key)!.Title} {BenchCompare.Format(x.Value.Average, SensorNames.Find(x.Key)!.Unit)} on average, {BenchCompare.Format(x.Value.Max, SensorNames.Find(x.Key)!.Unit)} at most")))}</p>");
            sb.Append($"<p class=\"muted\">{H(string.Join("; ", r.Config.Concat(r.Details).Select(c => $"{c.Key}: {c.Value}")))}</p>");
        }
        return Page(s.Name, sb.ToString());
    }

    public static string Report(BenchComparison c, string name)
    {
        var sb = new StringBuilder();
        sb.Append($"<h1>{H(name)}</h1><div class=\"box\"><b>{H(c.Headline)}</b><br>{H(c.Explanation)}</div>");
        Facts(sb, [("Before", string.Join("\n", c.Before.Select(s => $"{s.Name}, {s.Started:g}"))), ("After", string.Join("\n", c.After.Select(s => $"{s.Name}, {s.Started:g}"))), .. About(c.Before[0])]);
        if (c.Issues.Count > 0) sb.Append("<h2>Keep in mind</h2><ul>" + string.Concat(c.Issues.Select(i => $"<li class=\"{(i.Blocks ? "warn" : "")}\">{H(i.Text)}</li>")) + "</ul>");
        if (c.Changes.Count > 0) { sb.Append("<h2>Settings that differ</h2>"); Facts(sb, c.Changes.Select(x => (x.Name, $"{x.Before} → {x.After}"))); }
        foreach (var test in c.Metrics.GroupBy(m => m.TestId))
        {
            sb.Append($"<h2>{H(BenchCatalog.CategoryTitle(test.First().Category))}: {H(test.First().Test)}</h2><table><tr><th>Result</th><th class=\"n\">Before</th><th class=\"n\">After</th><th class=\"n\">Difference</th><th class=\"n\">Change</th><th>Conclusion</th></tr>");
            foreach (var m in test)
            {
                var tone = m.Verdict switch { BenchVerdict.Improved => "ok", BenchVerdict.Degraded or BenchVerdict.LikelyDegraded => "warn", _ => "" };
                sb.Append($"<tr><td>{H(m.Label)}</td><td class=\"n\">{H(BenchCompare.Format(m.BeforeMean, m.Unit))}</td><td class=\"n\">{H(BenchCompare.Format(m.AfterMean, m.Unit))}</td><td class=\"n\">{H(Signed(m.Difference, m.Unit))}</td><td class=\"n\">{H(m.Percent is { } p ? Signed(p, "%") : "")}</td><td class=\"{tone}\">{H(BenchCompare.VerdictText(m.Verdict))} <span class=\"muted\">{H(m.Why)}</span></td></tr>");
            }
            sb.Append("</table>");
        }
        return Page(name, sb.ToString());
    }

    public static string Signed(double v, string unit) => (v > 0 ? "+" : v < 0 ? "−" : "") + BenchCompare.Format(Math.Abs(v), unit);

    public static string StatusText(SessionStatus s) => s switch
    {
        SessionStatus.Completed => "Completed", SessionStatus.Partial => "Completed with some tests missing", SessionStatus.Cancelled => "Stopped early", SessionStatus.Interrupted => "Cut off before it ended",
        SessionStatus.Failed => "Failed", _ => "Running",
    };
}
