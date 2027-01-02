using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Benchmark;

internal static unsafe class MemoryBench
{
    public static BenchResult Run(BenchContext x) => x.Step.TestId == "memory.latency" ? Latency(x) : Bandwidth(x);

    private static void Describe(BenchResult r)
    {
        try
        {
            var (modules, slots) = MemoryModules.Read();
            if (modules.Count == 0) return;
            r.Details["Modules"] = $"{modules.Count} in {slots} slots: " + string.Join(", ", modules.Select(m => $"{m.Bytes >> 30} GB {m.Type}").Distinct());
            if (modules[0].SpeedMts is { } mts)
            {
                r.Details["Effective speed, from the firmware"] = $"{mts} MT/s";
                // 64 bits per channel. Windows doesn't say how many channels are in use, so none is assumed.
                r.Details["Highest possible per channel, calculated"] = $"{mts * 8 / 1000.0:0.0} GB/s";
            }
        }
        catch (Exception ex) { Log.Warn("Memory modules: " + ex.Message); }
    }

    internal static long BufferBytes(long cache, long free) => Math.Clamp(cache * 4, 256L << 20, Math.Max(256L << 20, free / 4)) / 4096 * 4096;

    private static BenchResult Bandwidth(BenchContext x)
    {
        if (!Vector256.IsHardwareAccelerated) throw new BenchUnsupportedException("This processor has no 256-bit vector instructions (AVX2), which the bandwidth test is made of.");
        var threads = Math.Clamp(SystemInfoService.ProcessorCounts().Cores, 1, 16);
        long cache = LastLevelCache() ?? 32L << 20, free = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        var size = BufferBytes(cache, free);
        var part = size / threads / 4096 * 4096;
        var r = x.NewResult();
        r.Config["Threads"] = threads.ToString();
        r.Config["Buffer"] = $"{size >> 20} MB" + ", twice for copying";
        r.Config["Instructions"] = "256-bit, non-temporal stores";
        r.Config["Seconds"] = x.Seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        r.Details["Last-level cache"] = $"{cache >> 20} MB";
        Describe(r);
        x.Plan(x.Repeats * 3);
        x.Phase("Filling the buffers");
        using var a = new Block(size);
        using var b = new Block(size);
        // Each thread touches its own part first, so on PCs with several memory nodes it is near that thread.
        CpuBench.Rate(threads, 0, i => () => { Write(a.At + i * part, part, 1); Write(b.At + i * part, part, 1); return true; }, x.Token);
        List<double> read = [], write = [], copy = [];
        for (var n = 0; n < x.Repeats; n++)
            foreach (var (list, name) in new[] { (read, "Reading"), (write, "Writing"), (copy, "Copying") })
            {
                x.Phase($"{name}, {n + 1} of {x.Repeats}");
                list.Add(CpuBench.Rate(threads, x.Seconds, i =>
                {
                    byte* from = a.At + i * part, to = b.At + i * part;
                    // The buffer holds ones in every 64-bit place, which an even number of them cancels to zero.
                    if (list == read) return () => Read(from, part) == 0;
                    if (list == write) return () => { Write(to, part, 1); return true; };
                    return () => { Copy(from, to, part); return true; };
                }, x.Token) * part / 1e9);
                x.Measured(list[^1], "GB/s");
            }
        if (Read(b.At, part) != 0) throw new BenchWrongResultException("Memory returned something else than what was written. That points to an unstable memory setting or a faulty module.");
        r.Add("read", "Read", "GB/s", MetricBetter.Higher, read, primary: true);
        r.Add("write", "Write", "GB/s", MetricBetter.Higher, write, primary: true);
        r.Add("copy", "Copy", "GB/s", MetricBetter.Higher, copy, primary: true);
        return r;
    }

    private sealed class Block(long bytes) : IDisposable
    {
        public byte* At { get; } = (byte*)NativeMemory.AlignedAlloc((nuint)bytes, 4096);
        public void Dispose() => NativeMemory.AlignedFree(At);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static ulong Read(byte* p, long bytes)
    {
        Vector256<ulong> a = default, b = default, c = default, d = default;
        for (var end = p + bytes; p < end; p += 256)
        {
            a ^= Vector256.LoadAligned((ulong*)p); b ^= Vector256.LoadAligned((ulong*)(p + 32)); c ^= Vector256.LoadAligned((ulong*)(p + 64)); d ^= Vector256.LoadAligned((ulong*)(p + 96));
            a ^= Vector256.LoadAligned((ulong*)(p + 128)); b ^= Vector256.LoadAligned((ulong*)(p + 160)); c ^= Vector256.LoadAligned((ulong*)(p + 192)); d ^= Vector256.LoadAligned((ulong*)(p + 224));
        }
        var all = a | b | c | d;
        return all[0] | all[1] | all[2] | all[3];
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Write(byte* p, long bytes, ulong value)
    {
        var v = Vector256.Create(value);
        for (var end = p + bytes; p < end; p += 128)
        {
            v.StoreAlignedNonTemporal((ulong*)p); v.StoreAlignedNonTemporal((ulong*)(p + 32));
            v.StoreAlignedNonTemporal((ulong*)(p + 64)); v.StoreAlignedNonTemporal((ulong*)(p + 96));
        }
        Interlocked.MemoryBarrier(); // waits for the stores to leave the processor
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static void Copy(byte* from, byte* to, long bytes)
    {
        for (var end = from + bytes; from < end; from += 128, to += 128)
        {
            Vector256.LoadAligned((ulong*)from).StoreAlignedNonTemporal((ulong*)to); Vector256.LoadAligned((ulong*)(from + 32)).StoreAlignedNonTemporal((ulong*)(to + 32));
            Vector256.LoadAligned((ulong*)(from + 64)).StoreAlignedNonTemporal((ulong*)(to + 64)); Vector256.LoadAligned((ulong*)(from + 96)).StoreAlignedNonTemporal((ulong*)(to + 96));
        }
        Interlocked.MemoryBarrier();
    }

    // ---------- Latency ----------

    private const int Line = 64;

    /// <summary>
    /// Links every 64-byte line of a block into one single loop in random order (Sattolo's shuffle), so the walk visits all of them
    /// before it repeats.
    /// </summary>
    internal static void Link(byte* p, int lines, int seed)
    {
        var order = new int[lines];
        for (var i = 0; i < lines; i++) order[i] = i;
        var random = new Random(seed);
        for (var i = lines - 1; i > 0; i--) { var j = random.Next(i); (order[i], order[j]) = (order[j], order[i]); }
        for (var i = 0; i < lines; i++) *(byte**)(p + (long)i * Line) = p + (long)order[i] * Line;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    internal static byte* Walk(byte* p, int steps)
    {
        for (var i = 0; i < steps; i += 8) { p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; p = *(byte**)p; }
        return p;
    }

    private static BenchResult Latency(BenchContext x)
    {
        (string Key, string Label, int Kb)[] sizes = [("32k", "32 KB, first-level cache", 32), ("512k", "512 KB, usually second-level cache", 512), ("8m", "8 MB, usually last-level cache", 8192), ("memory", "Memory (256 MB)", 262144)];
        var r = x.NewResult();
        r.Config["Sizes"] = string.Join(", ", sizes.Select(s => s.Kb < 1024 ? s.Kb + " KB" : s.Kb / 1024 + " MB"));
        r.Config["Pages"] = "4 KB";
        r.Config["Seconds"] = x.Seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        Describe(r);
        x.Plan(x.Repeats * sizes.Length);
        var all = sizes.Select(_ => new List<double>()).ToList();
        using var block = new Block((long)sizes[^1].Kb << 10);
        // One size at a time, as linking a large block takes longer than measuring it.
        for (var s = 0; s < sizes.Length; s++)
        {
            x.Phase(sizes[s].Label + ", preparing");
            Link(block.At, sizes[s].Kb * 1024 / Line, 7);
            var p = Walk(block.At, Math.Min(sizes[s].Kb * 1024 / Line, 1 << 20));
            for (var n = 0; n < x.Repeats; n++)
            {
                x.Phase($"{sizes[s].Label}, {n + 1} of {x.Repeats}");
                const int batch = 1 << 16;
                long steps = 0;
                var start = Stopwatch.GetTimestamp();
                TimeSpan t;
                do { p = Walk(p, batch); steps += batch; t = Stopwatch.GetElapsedTime(start); } while (t.TotalSeconds < x.Seconds && !x.Token.IsCancellationRequested);
                all[s].Add(t.TotalNanoseconds / steps);
                x.Measured(all[s][^1], "ns");
            }
            if (p < block.At || p >= block.At + ((long)sizes[s].Kb << 10)) throw new BenchWrongResultException("Memory returned a wrong address. That points to an unstable memory setting or a faulty module.");
        }
        for (var s = sizes.Length - 1; s >= 0; s--) r.Add(sizes[s].Key, sizes[s].Label, "ns", MetricBetter.Lower, all[s], primary: s == sizes.Length - 1);
        r.Series.Add(new BenchSeries { Name = "Latency by size", XUnit = "KB", YUnit = "ns", X = sizes.Select(s => (double)s.Kb).ToList(), Y = all.Select(l => l.Average()).ToList(), Labels = sizes.Select(s => s.Kb < 1024 ? s.Kb + " KB" : s.Kb / 1024 + " MB").ToList() });
        return r;
    }

    // ---------- Cache size ----------

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetLogicalProcessorInformationEx(int relationship, byte[]? buffer, ref uint length);

    /// <summary>All last-level cache together, over every chiplet. Null if Windows doesn't say.</summary>
    internal static long? LastLevelCache()
    {
        uint length = 0;
        GetLogicalProcessorInformationEx(2, null, ref length); // RelationCache
        if (length == 0) return null;
        var b = new byte[length];
        return GetLogicalProcessorInformationEx(2, b, ref length) ? ParseCache(b.AsSpan(0, (int)length)) : null;
    }

    internal static long? ParseCache(ReadOnlySpan<byte> b)
    {
        var levels = new Dictionary<int, long>();
        while (b.Length >= 16)
        {
            var size = BitConverter.ToInt32(b[4..]);
            if (size < 16 || size > b.Length) break;
            // CACHE_RELATIONSHIP at 8: Level, Associativity, LineSize (2), CacheSize (4).
            if (BitConverter.ToInt32(b) == 2) levels[b[8]] = levels.GetValueOrDefault(b[8]) + BitConverter.ToUInt32(b[12..]);
            b = b[size..];
        }
        return levels.Count == 0 ? null : levels[levels.Keys.Max()];
    }
}
