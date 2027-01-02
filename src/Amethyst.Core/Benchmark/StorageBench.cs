using Amethyst.Core.Diagnostics;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Benchmark;

/// <param name="Folder">Where its test file would go.</param>
public sealed record BenchDrive(string Letter, string Model, string Kind, string FileSystem, long Free, long Total, DiskHealth Health, string Folder, bool IsSystem)
{
    public string Title => $"{Letter} {Model} ({Kind})";
}

public static class StorageBench
{
    /// <summary>Drives of this PC a test can run on. Network drives and removable media are left out.</summary>
    public static List<BenchDrive> Drives()
    {
        var disks = StorageDevices.List();
        var system = Path.GetPathRoot(Environment.SystemDirectory)![..2];
        var list = new List<BenchDrive>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed))
        {
            try
            {
                if (!d.IsReady) continue;
                var letter = d.Name[..2];
                var disk = disks.FirstOrDefault(x => x.Letters.Split(' ').Contains(letter, StringComparer.OrdinalIgnoreCase));
                // Programs without administrator rights may not put files everywhere on the Windows drive, but always in their temporary folder.
                var temp = Path.GetTempPath();
                var root = letter.Equals(system, StringComparison.OrdinalIgnoreCase) && temp.StartsWith(letter, StringComparison.OrdinalIgnoreCase) ? temp : d.Name;
                list.Add(new(letter, disk?.Model ?? "Unknown drive", disk?.Kind ?? "Drive", d.DriveFormat, d.AvailableFreeSpace, d.TotalSize, disk?.Health ?? DiskHealth.Unknown, Path.Combine(root, StorageSafety.FolderName), letter.Equals(system, StringComparison.OrdinalIgnoreCase)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    internal static BenchResult Run(BenchContext x)
    {
        var drives = Drives();
        var drive = x.Step.Drive == null ? drives.FirstOrDefault(d => d.IsSystem) : drives.FirstOrDefault(d => d.Letter.Equals(x.Step.Drive, StringComparison.OrdinalIgnoreCase));
        if (drive == null) throw new BenchUnsupportedException(x.Step.Drive == null ? "The Windows drive couldn't be found." : $"Drive {x.Step.Drive} isn't there any more, or isn't a drive inside this PC.");
        if (StorageSafety.Refuse((long)x.Step.SizeMb!.Value << 20, drive.Free, drive.Total, writable: true, drive.Health) is { } no) throw new BenchUnsupportedException(no);
        return Run(x, drive, size => new TestFile(drive.Folder, size));
    }

    /// <param name="open">Makes the target to test; replaced in the unit tests, which write nothing.</param>
    internal static BenchResult Run(BenchContext x, BenchDrive drive, Func<long, IStorageTarget> open)
    {
        var size = (long)x.Step.SizeMb!.Value << 20;
        var r = x.NewResult();
        r.Config["Drive"] = $"{drive.Model} ({drive.Kind})";
        r.Config["Volume"] = $"{drive.Letter} {drive.FileSystem}";
        r.Config["Test file"] = x.Step.SizeMb + " MB";
        r.Config["Caching"] = "past the file cache, write-through";
        if (x.Step.TestId != "storage.sustained") r.Config["Seconds"] = x.Seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        r.Details["Free before the test"] = $"{drive.Free / 1e9:0} GB of {drive.Total / 1e9:0} GB";
        long written = 0;

        (int Block, int Depth, bool Write, string Key, string Label)[] passes = x.Step.TestId switch
        {
            "storage.sequential" => [(1 << 20, 8, false, "readQ8", "Read, 1 MB, queue depth 8"), (1 << 20, 8, true, "writeQ8", "Write, 1 MB, queue depth 8"), (1 << 20, 1, false, "readQ1", "Read, 1 MB, queue depth 1"), (1 << 20, 1, true, "writeQ1", "Write, 1 MB, queue depth 1")],
            "storage.random" => [(4096, 1, false, "readQ1", "Read, 4 KB, queue depth 1"), (4096, 1, true, "writeQ1", "Write, 4 KB, queue depth 1"), (4096, 32, false, "readQ32", "Read, 4 KB, queue depth 32"), (4096, 32, true, "writeQ32", "Write, 4 KB, queue depth 32")],
            "storage.blocks" => [.. from depth in new[] { 1, 4, 16 } from kb in new[] { 4, 16, 64, 256, 1024 } select (kb << 10, depth, false, $"{kb}kQ{depth}", $"{(kb < 1024 ? kb + " KB" : "1 MB")}, queue depth {depth}")],
            "storage.sustained" => [],
            _ => throw new BenchUnsupportedException("This version can't run that test."),
        };
        x.Plan(passes.Length * x.Repeats + 1);
        x.Phase("Creating the test file");
        using var target = open(size);
        List<double> seconds = [], rates = [];
        long lastBytes = 0;
        double lastAt = 0;
        var fill = target.Fill((bytes, at) =>
        {
            seconds.Add(at);
            rates.Add((bytes - lastBytes) / 1e6 / (at - lastAt));
            (lastBytes, lastAt) = (bytes, at);
            x.Within((double)bytes / size, rates[^1], "MB/s");
        }, x.Token);
        written += fill.Bytes;
        x.Measured(fill.MegabytesPerSecond, "MB/s");

        if (x.Step.TestId == "storage.sustained")
        {
            r.Add("average", "Average write rate", "MB/s", MetricBetter.Higher, [fill.MegabytesPerSecond], primary: true);
            if (rates.Count >= 3)
            {
                r.Add("slowest", "Slowest second", "MB/s", MetricBetter.Higher, [rates.Min()], primary: true);
                r.Series.Add(new BenchSeries { Name = "Write rate over time", XUnit = "s", YUnit = "MB/s", X = seconds, Y = rates });
            }
        }
        else Measure();
        r.Details["Written to the drive"] = $"{written / 1e9:0.0} GB";
        return r;

        void Measure()
        {
            var results = passes.Select(_ => new List<StoragePassResult>()).ToList();
            for (var n = 0; n < x.Repeats; n++)
                for (var i = 0; i < passes.Length; i++)
                {
                    var p = passes[i];
                    x.Phase($"{p.Label}, {n + 1} of {x.Repeats}");
                    var one = target.Run(new(p.Write, x.Step.TestId != "storage.sequential", p.Block, p.Depth, x.Seconds, p.Write ? StorageSafety.WriteLimit(size) : long.MaxValue, Seed: n * 100 + i + 1), x.Token);
                    if (p.Write) written += one.Bytes;
                    results[i].Add(one);
                    x.Measured(one.MegabytesPerSecond, "MB/s");
                }
            for (var i = 0; i < passes.Length; i++)
            {
                var (p, list) = (passes[i], results[i]);
                var small = x.Step.TestId == "storage.random";
                r.Add(p.Key, p.Label, "MB/s", MetricBetter.Higher, list.Select(y => y.MegabytesPerSecond), primary: x.Step.TestId != "storage.blocks" || p.Key is "4kQ1" or "64kQ4" or "1024kQ16");
                if (small) r.Add(p.Key + "Iops", p.Label + ", operations", "per s", MetricBetter.Higher, list.Select(y => y.OperationsPerSecond));
                if (!small && x.Step.TestId != "storage.sequential") continue;
                r.Add(p.Key + "Latency", p.Label + ", average latency", "µs", MetricBetter.Lower, list.Select(y => y.Latency.Average));
                r.Add(p.Key + "P99", p.Label + ", 99% within", "µs", MetricBetter.Lower, list.Select(y => y.Latency.Percentile(99)));
            }
            if (x.Step.TestId != "storage.blocks") return;
            foreach (var depth in passes.GroupBy(p => p.Depth))
            {
                var index = depth.Select(p => Array.IndexOf(passes, p)).ToList();
                r.Series.Add(new BenchSeries { Name = $"Queue depth {depth.Key}", XUnit = "KB", YUnit = "MB/s", X = index.Select(i => passes[i].Block / 1024.0).ToList(), Y = index.Select(i => results[i].Average(y => y.MegabytesPerSecond)).ToList(), Labels = depth.Select(p => p.Block < 1 << 20 ? p.Block / 1024 + " KB" : "1 MB").ToList() });
            }
        }
    }
}
