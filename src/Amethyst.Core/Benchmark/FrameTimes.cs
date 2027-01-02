using System.Globalization;
using System.Text.Json;
using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

/// <summary>A frame that took much longer than its neighbours.</summary>
public sealed record Stutter(double AtSeconds, double Milliseconds, double UsualMilliseconds);

/// <summary>What the frame times of a game say. A figure that needs more frames than there are is null.</summary>
public sealed record FrameStats(int Frames, double Seconds, double AverageFps, double? Low1Fps, double? Low01Fps, double MedianMs, double P99Ms, double StdDevMs, double StepMs, IReadOnlyList<Stutter> Stutters)
{
    public double StuttersPerMinute => Stutters.Count / Seconds * 60;

    public static FrameStats From(IReadOnlyList<double> ms)
    {
        if (ms.Count < 2) throw new InvalidDataException("There are too few frames to work with.");
        var sorted = ms.Order().ToList();
        var total = ms.Sum();
        // The average time of the slowest share of frames, as a rate. Needs at least one whole frame in that share.
        double? Low(double share) => ms.Count * share < 1 ? null : 1000 / sorted.TakeLast((int)(ms.Count * share)).Average();
        return new(ms.Count, total / 1000, 1000 * ms.Count / total, Low(0.01), Low(0.001), BenchStats.Percentile(sorted, 50), BenchStats.Percentile(sorted, 99), BenchStats.StdDev(ms),
            Enumerable.Range(1, ms.Count - 1).Average(i => Math.Abs(ms[i] - ms[i - 1])), FindStutters(ms));
    }

    /// <summary>Frames that take at least twice, and at least 8 ms more than, the median of the 15 before and after them.</summary>
    internal static List<Stutter> FindStutters(IReadOnlyList<double> ms)
    {
        var list = new List<Stutter>();
        double at = 0;
        for (var i = 0; i < ms.Count; i++)
        {
            at += ms[i];
            if (ms[i] < 8) continue; // can't be one; saves looking at the neighbours of most frames
            int from = Math.Max(0, i - 15), to = Math.Min(ms.Count, i + 16);
            var usual = BenchStats.Median(Enumerable.Range(from, to - from).Where(k => k != i).Select(k => ms[k]));
            if (ms[i] >= 2 * usual && ms[i] >= usual + 8) list.Add(new(at / 1000, ms[i], usual));
        }
        return list;
    }
}

/// <summary>A recording of a game, from Amethyst's own capture or from another program's file.</summary>
public sealed class FrameCapture
{
    public string Application { get; init; } = "";
    public string Source { get; init; } = "";
    public List<double> FrameMs { get; init; } = [];
    /// <summary>Sensor columns that were in the file, by <see cref="SensorNames"/> key.</summary>
    public Dictionary<string, SensorStat> Sensors { get; init; } = [];
    public Dictionary<string, string> Details { get; init; } = [];

    public BenchResult ToResult(string? framesFile)
    {
        var s = FrameStats.From(FrameMs);
        var t = BenchCatalog.Find(BenchCatalog.GameCapture)!;
        var r = new BenchResult { TestId = t.Id, Category = t.Category, Title = Application.Length > 0 ? Application : t.Title, EngineVersion = t.Version, Status = ResultStatus.Completed, Seconds = s.Seconds, FramesFile = framesFile };
        r.Config["Game"] = Application;
        r.Config["Recorded by"] = Source;
        r.Details["Frames"] = s.Frames.ToString("#,0");
        r.Details["Length"] = $"{s.Seconds:0.0} s";
        foreach (var (k, v) in Details) r.Details[k] = v;
        r.Add("fps", "Average FPS", "FPS", MetricBetter.Higher, [s.AverageFps], primary: true);
        if (s.Low1Fps is { } l1) r.Add("low1", "1% low", "FPS", MetricBetter.Higher, [l1], primary: true);
        else r.Details["1% low"] = "Unavailable: needs at least 100 frames";
        if (s.Low01Fps is { } l01) r.Add("low01", "0.1% low", "FPS", MetricBetter.Higher, [l01], primary: true);
        else r.Details["0.1% low"] = "Unavailable: needs at least 1,000 frames";
        r.Add("median", "Median frame time", "ms", MetricBetter.Lower, [s.MedianMs]);
        r.Add("p99", "99% of frames within", "ms", MetricBetter.Lower, [s.P99Ms]);
        r.Add("deviation", "Standard deviation of frame time", "ms", MetricBetter.Lower, [s.StdDevMs]);
        r.Add("step", "Average change from frame to frame", "ms", MetricBetter.Lower, [s.StepMs]);
        r.Add("stutters", "Stutters per minute", "", MetricBetter.Lower, [s.StuttersPerMinute]);
        foreach (var (k, v) in Sensors) r.Sensors[k] = v;
        return r;
    }
}

/// <summary>Reads captures made by PresentMon and programs built on it (CapFrameX, OCAT, FrameView), and any CSV with a frame time column.</summary>
public static class CaptureFile
{
    private const long MaxBytes = 512L << 20;

    /// <summary>Names of the column with the time from one frame to the next, best first. Compared without case, spaces and punctuation.</summary>
    private static readonly string[] FrameColumns = ["msbetweenpresents", "frametime", "msbetweenappstart", "frametimems", "frametimesms", "frametimes"];

    private static readonly (string Column, string Sensor, double Factor)[] SensorColumns =
    [
        ("gpuutilization", "gpuLoad", 1), ("gpuutil", "gpuLoad", 1), ("gpu0util", "gpuLoad", 1), ("cpuutilization", "cpuLoad", 1), ("cpuutil", "cpuLoad", 1), ("gputemperature", "gpuTemp", 1), ("gpu0tempc", "gpuTemp", 1), ("cputemperature", "cpuTemp", 1), ("cpupackagetempc", "cpuTemp", 1), ("cputempc", "cpuTemp", 1),
        ("gpufrequency", "gpuClock", 1), ("gpu0clkmhz", "gpuClock", 1), ("cpufrequency", "cpuClock", 1), ("cpuclkmhz", "cpuClock", 1), ("gpupower", "gpuPower", 1), ("cpupower", "cpuPower", 1), ("cpupackagepowerw", "cpuPower", 1), ("gpumemused", "vram", 1),
    ];

    public static FrameCapture Read(string path, string? application = null)
    {
        if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("The file is larger than 512 MB.");
        using var reader = new StreamReader(path);
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) return ReadCsv(reader, application);
        return ReadJson(reader.ReadToEnd());
    }

    private static string Plain(string s) => new(s.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <param name="application">Takes only this program's frames. Without it, the program with the most frames.</param>
    public static FrameCapture ReadCsv(TextReader reader, string? application = null)
    {
        // Some programs put comment lines or a summary above the table.
        string[]? header = null;
        var at = -1;
        var separator = ',';
        for (var i = 0; i < 60 && header == null && reader.ReadLine() is { } line; i++)
        {
            if (line.StartsWith("//", StringComparison.Ordinal)) continue;
            separator = line.Count(c => c == ';') > line.Count(c => c == ',') ? ';' : ',';
            var cells = Split(line, separator).Select(Plain).ToArray();
            foreach (var name in FrameColumns) if ((at = Array.IndexOf(cells, name)) >= 0) { header = cells; break; }
        }
        if (header == null) throw new InvalidDataException("No column with frame times was found. Files from PresentMon, CapFrameX, OCAT and FrameView work, and any CSV with a column named MsBetweenPresents or FrameTime.");
        int app = Array.IndexOf(header, "application"), runtime = Array.IndexOf(header, "presentruntime"), mode = Array.IndexOf(header, "presentmode"), swap = Array.IndexOf(header, "swapchainaddress");
        var sensors = SensorColumns.Select(s => (s.Sensor, s.Factor, Index: Array.IndexOf(header, s.Column))).Where(s => s.Index >= 0).DistinctBy(s => s.Sensor).ToList();
        var groups = new Dictionary<(string App, string Swap), (List<double> Ms, Dictionary<string, List<double>> Sensors, string Runtime, string Mode)>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0) continue;
            var c = Split(line, separator);
            if (c.Count <= at || !Number(c[at], separator, out var ms) || ms <= 0 || ms > 60_000) continue; // "NA", a repeated header, or the first frame, which has none
            var name = app >= 0 && app < c.Count ? c[app] : "";
            if (application != null && app >= 0 && !name.Equals(application, StringComparison.OrdinalIgnoreCase)) continue;
            // A launcher or overlay can draw to a surface of its own. Mixing the two would halve every frame time.
            var key = (name, swap >= 0 && swap < c.Count ? c[swap] : "");
            if (!groups.TryGetValue(key, out var g)) groups[key] = g = ([], [], runtime >= 0 && runtime < c.Count ? c[runtime] : "", mode >= 0 && mode < c.Count ? c[mode] : "");
            g.Ms.Add(ms);
            foreach (var (sensor, factor, index) in sensors)
                if (index < c.Count && Number(c[index], separator, out var v) && v > 0) { if (!g.Sensors.TryGetValue(sensor, out var l)) g.Sensors[sensor] = l = []; l.Add(v * factor); }
        }
        if (groups.Count == 0) throw new InvalidDataException(application == null ? "The file has no frames in it." : $"The file has no frames of {application} in it.");
        var (best, data) = groups.MaxBy(g => g.Value.Ms.Count);
        if (data.Ms.Count < 2) throw new InvalidDataException("The file has too few frames in it.");
        var details = new Dictionary<string, string>();
        if (data.Runtime.Length > 0) details["Graphics interface"] = data.Runtime;
        if (data.Mode.Length > 0) details["Presented as"] = data.Mode;
        if (groups.Count > 1) details["Left out"] = $"{groups.Values.Sum(g => g.Ms.Count) - data.Ms.Count:#,0} frames of other programs or windows";
        return new FrameCapture { Application = best.App, Source = app >= 0 ? "PresentMon format" : "CSV file", FrameMs = data.Ms, Details = details, Sensors = data.Sensors.ToDictionary(s => s.Key, s => new SensorStat(s.Value.Average(), s.Value.Min(), s.Value.Max(), s.Value.Count)) };
    }

    /// <summary>A CapFrameX record. Its runs are put one after the other.</summary>
    public static FrameCapture ReadJson(string text)
    {
        try
        {
            using var doc = JsonDocument.Parse(text);
            var ms = new List<double>();
            foreach (var run in doc.RootElement.GetProperty("Runs").EnumerateArray())
                ms.AddRange(run.GetProperty("CaptureData").GetProperty("MsBetweenPresents").EnumerateArray().Select(v => v.GetDouble()).Where(v => v is > 0 and <= 60_000));
            if (ms.Count < 2) throw new InvalidDataException("The file has too few frames in it.");
            var game = doc.RootElement.TryGetProperty("Info", out var info) && info.ValueKind == JsonValueKind.Object && info.TryGetProperty("ProcessName", out var p) ? p.ToString() : "";
            return new FrameCapture { Application = game, Source = "CapFrameX", FrameMs = ms };
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException) { throw new InvalidDataException("This isn't a CapFrameX record. JSON files of other programs can't be read; use their CSV export."); }
    }

    /// <summary>Semicolons between the fields mean a decimal comma is possible.</summary>
    private static bool Number(string s, char separator, out double v) =>
        double.TryParse(separator == ';' ? s.Replace(',', '.') : s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);

    internal static List<string> Split(string line, char separator)
    {
        var list = new List<string>();
        if (!line.Contains('"')) { list.AddRange(line.Split(separator, StringSplitOptions.TrimEntries)); return list; }
        var sb = new System.Text.StringBuilder();
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '"') { if (quoted && i + 1 < line.Length && line[i + 1] == '"') { sb.Append('"'); i++; } else quoted = !quoted; }
            else if (c == separator && !quoted) { list.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        list.Add(sb.ToString().Trim());
        return list;
    }
}
