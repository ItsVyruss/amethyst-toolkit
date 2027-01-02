using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

internal static unsafe class LatencyBench
{
    public static BenchResult Run(BenchContext x) => x.Step.TestId switch
    {
        "system.tasks" => Tasks(x),
        "latency.scheduling" => Scheduling(x),
        "latency.cores" => Cores(x),
        _ => throw new BenchUnsupportedException("This version can't run that test."),
    };

    // ---------- Everyday operations ----------

    private static BenchResult Tasks(BenchContext x)
    {
        const int programs = 20, files = 200, megabytes = 64;
        var r = x.NewResult();
        r.Config["Programs"] = programs.ToString();
        r.Config["Files"] = $"{files} of 4 KB";
        r.Config["Memory"] = megabytes + " MB";
        x.Plan(x.Repeats * 3 + 1);
        List<double> start = [], file = [], memory = [];
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        var folder = Path.Combine(Path.GetTempPath(), "amethyst-bench-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            void Programs(int count)
            {
                for (var i = 0; i < count; i++)
                {
                    x.Token.ThrowIfCancellationRequested();
                    using var p = Process.Start(new ProcessStartInfo(cmd, "/d /c exit") { UseShellExecute = false, CreateNoWindow = true })!;
                    p.WaitForExit();
                }
            }
            x.Phase("Warming up");
            Programs(3);
            x.Measured(0, "");
            var data = new byte[4096];
            new Random(1).NextBytes(data);
            for (var n = 0; n < x.Repeats; n++)
            {
                x.Phase($"Starting programs, {n + 1} of {x.Repeats}");
                var t = Stopwatch.GetTimestamp();
                Programs(programs);
                start.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds / programs);
                x.Measured(start[^1], "ms");

                x.Phase($"Small files, {n + 1} of {x.Repeats}");
                t = Stopwatch.GetTimestamp();
                for (var i = 0; i < files; i++) File.WriteAllBytes(Path.Combine(folder, i + ".tmp"), data);
                for (var i = 0; i < files; i++) File.Delete(Path.Combine(folder, i + ".tmp"));
                file.Add(Stopwatch.GetElapsedTime(t).TotalMicroseconds / files);
                x.Measured(file[^1], "µs");

                x.Phase($"Getting memory, {n + 1} of {x.Repeats}");
                var best = new List<double>();
                for (var i = 0; i < 10; i++) best.Add(Touch((nuint)megabytes << 20));
                memory.Add(BenchStats.Median(best));
                x.Measured(memory[^1], "ms");
            }
        }
        finally { try { Directory.Delete(folder, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Infrastructure.Log.Warn("Benchmark files: " + ex.Message); } }
        r.Add("program", "Starting a program", "ms", MetricBetter.Lower, start, primary: true);
        r.Add("file", "Creating and deleting a small file", "µs", MetricBetter.Lower, file, primary: true);
        r.Add("memory", $"Getting {megabytes} MB of memory", "ms", MetricBetter.Lower, memory, primary: true);
        return r;
    }

    private static double Touch(nuint bytes)
    {
        var t = Stopwatch.GetTimestamp();
        var p = (byte*)VirtualAlloc(null, bytes, 0x3000, 4); // reserve and commit, read/write
        if (p == null) throw new OutOfMemoryException();
        for (nuint i = 0; i < bytes; i += 4096) p[i] = 1;
        VirtualFree(p, 0, 0x8000);
        return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
    }

    // ---------- Wake-ups and interruptions ----------

    private static BenchResult Scheduling(BenchContext x)
    {
        var r = x.NewResult();
        r.Config["Timer"] = "1 ms, high resolution";
        r.Config["Gap counted from"] = "10 µs";
        r.Config["Seconds"] = x.Seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        x.Plan(x.Repeats * 3);
        List<double> late = [], late99 = [], hand = [], hand99 = [], held = [], longest = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Timer, {n + 1} of {x.Repeats}");
            var h = Timer(x.Seconds, x.Token);
            late.Add(h.Average); late99.Add(h.Percentile(99));
            x.Measured(h.Average, "µs");
            x.Phase($"Hand-over, {n + 1} of {x.Repeats}");
            h = HandOver(x.Seconds / 2, x.Token);
            hand.Add(h.Average); hand99.Add(h.Percentile(99));
            x.Measured(h.Average, "µs");
            x.Phase($"Interruptions, {n + 1} of {x.Repeats}");
            var (share, max) = Interruptions(x.Seconds, x.Token);
            held.Add(share); longest.Add(max);
            x.Measured(max, "µs");
        }
        x.Token.ThrowIfCancellationRequested();
        r.Add("timer", "Timer late by", "µs", MetricBetter.Lower, late, primary: true);
        r.Add("timer99", "Timer, 99% within", "µs", MetricBetter.Lower, late99);
        r.Add("handover", "Waking another thread", "µs", MetricBetter.Lower, hand, primary: true);
        r.Add("handover99", "Waking another thread, 99% within", "µs", MetricBetter.Lower, hand99);
        r.Add("held", "Time held up", "%", MetricBetter.Lower, held, primary: true);
        r.Add("longest", "Longest interruption", "µs", MetricBetter.Lower, longest);
        return r;
    }

    private static LatencyHistogram Timer(double seconds, CancellationToken ct)
    {
        var timer = CreateWaitableTimerExW(IntPtr.Zero, null, 2, 0x1F0003); // CREATE_WAITABLE_TIMER_HIGH_RESOLUTION
        if (timer == IntPtr.Zero) throw new BenchUnsupportedException("High-resolution timers need Windows 10 version 1803 or later.");
        try
        {
            var h = new LatencyHistogram();
            var begin = Stopwatch.GetTimestamp();
            while (Stopwatch.GetElapsedTime(begin).TotalSeconds < seconds && !ct.IsCancellationRequested)
            {
                long due = -10_000; // 1 ms from now, in 100 ns
                var t = Stopwatch.GetTimestamp();
                if (!SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) throw new Win32Exception(Marshal.GetLastWin32Error());
                WaitForSingleObject(timer, 1000);
                h.Add(Math.Max(0, Stopwatch.GetElapsedTime(t).TotalMicroseconds - 1000));
            }
            return h;
        }
        finally { CloseHandle(timer); }
    }

    private static LatencyHistogram HandOver(double seconds, CancellationToken ct)
    {
        using var go = new AutoResetEvent(false);
        using var back = new AutoResetEvent(false);
        var end = false;
        var other = new Thread(() => { while (true) { go.WaitOne(); if (Volatile.Read(ref end)) return; back.Set(); } }) { IsBackground = true };
        other.Start();
        var h = new LatencyHistogram();
        var begin = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(begin).TotalSeconds < seconds && !ct.IsCancellationRequested)
        {
            var t = Stopwatch.GetTimestamp();
            go.Set();
            back.WaitOne();
            h.Add(Stopwatch.GetElapsedTime(t).TotalMicroseconds / 2);
        }
        Volatile.Write(ref end, true);
        go.Set();
        other.Join();
        return h;
    }

    /// <summary>The share of time, in percent, that a busy thread was kept from running, and the longest time in one piece in microseconds.</summary>
    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static (double Share, double Longest) Interruptions(double seconds, CancellationToken ct)
    {
        long frequency = Stopwatch.Frequency, gap = frequency / 100_000, length = (long)(seconds * frequency);
        long begin = Stopwatch.GetTimestamp(), last = begin, lost = 0, longest = 0;
        while (last - begin < length)
        {
            var now = Stopwatch.GetTimestamp();
            var d = now - last;
            last = now;
            if (d < gap) continue;
            lost += d;
            longest = Math.Max(longest, d);
            if (ct.IsCancellationRequested) break;
        }
        return (100.0 * lost / (last - begin), longest * 1e6 / frequency);
    }

    // ---------- Core to core ----------

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    private struct Mailbox { [FieldOffset(128)] public long Value; }

    private static BenchResult Cores(BenchContext x)
    {
        var count = Math.Min(Environment.ProcessorCount, 64);
        if (count < 2) throw new BenchUnsupportedException("This test needs at least two hardware threads.");
        // A program can be kept off some of them (by affinity), which is not an error.
        GetProcessAffinityMask(GetCurrentProcess(), out var allowed, out _);
        var cpus = Enumerable.Range(0, count).Where(i => (allowed >> i & 1) != 0).ToList();
        if (cpus.Count < 2) throw new BenchUnsupportedException("Amethyst may use only one hardware thread, so there is nothing to measure between.");
        var r = x.NewResult();
        r.Config["Hardware threads"] = cpus.Count.ToString();
        r.Config["Measured from"] = "hardware thread " + cpus[0];
        r.Config["Seconds"] = x.Seconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
        x.Plan(x.Repeats * (cpus.Count - 1));
        var all = cpus.Skip(1).Select(_ => new List<double>()).ToList();
        for (var n = 0; n < x.Repeats; n++)
            for (var i = 1; i < cpus.Count; i++)
            {
                x.Phase($"Thread {cpus[0]} to {cpus[i]}, {n + 1} of {x.Repeats}");
                all[i - 1].Add(PingPong(cpus[0], cpus[i], x.Seconds));
                x.Measured(all[i - 1][^1], "ns");
            }
        List<double> Each(Func<IEnumerable<double>, double> f) => Enumerable.Range(0, x.Repeats).Select(n => f(all.Select(l => l[n]))).ToList();
        r.Add("average", "Average", "ns", MetricBetter.Lower, Each(v => v.Average()), primary: true);
        r.Add("nearest", "Nearest", "ns", MetricBetter.Lower, Each(v => v.Min()));
        r.Add("farthest", "Farthest", "ns", MetricBetter.Lower, Each(v => v.Max()), primary: true);
        r.Series.Add(new BenchSeries { Name = "From thread " + cpus[0], XUnit = "", YUnit = "ns", X = cpus.Skip(1).Select(c => (double)c).ToList(), Y = all.Select(l => l.Average()).ToList(), Labels = cpus.Skip(1).Select(c => c.ToString()).ToList() });
        return r;
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static double PingPong(int a, int b, double seconds)
    {
        var box = (Mailbox*)NativeMemory.AlignedAlloc((nuint)sizeof(Mailbox), 128);
        box->Value = 0;
        try
        {
            const long stop = long.MinValue;
            var failed = false;
            var other = new Thread(() =>
            {
                if (SetThreadAffinityMask(GetCurrentThread(), (nuint)1 << b) == 0) { Volatile.Write(ref failed, true); return; }
                long next = 1;
                while (true)
                {
                    long v;
                    var spins = 0;
                    while ((v = Volatile.Read(ref box->Value)) != next && v != stop) if (++spins > 100_000) { Thread.Yield(); spins = 0; }
                    if (v == stop) return;
                    Volatile.Write(ref box->Value, next + 1);
                    next += 2;
                }
            }) { IsBackground = true };
            double result = double.NaN;
            var first = new Thread(() =>
            {
                if (SetThreadAffinityMask(GetCurrentThread(), (nuint)1 << a) == 0) { Volatile.Write(ref failed, true); Volatile.Write(ref box->Value, stop); return; }
                long v = 0, rounds = 0, start = 0;
                // The first rounds wait for the other thread to start and aren't counted.
                for (var i = 0; ; i++)
                {
                    if (i == 200) start = Stopwatch.GetTimestamp();
                    Volatile.Write(ref box->Value, v + 1);
                    var spins = 0;
                    while (Volatile.Read(ref box->Value) != v + 2) if (++spins > 100_000) { if (Volatile.Read(ref failed)) return; Thread.Yield(); spins = 0; }
                    v += 2;
                    if (i < 200) continue;
                    rounds++;
                    if (rounds % 1024 == 0 && Stopwatch.GetElapsedTime(start).TotalSeconds >= seconds) break;
                }
                result = Stopwatch.GetElapsedTime(start).TotalNanoseconds / rounds / 2;
                Volatile.Write(ref box->Value, stop);
            }) { IsBackground = true };
            other.Start();
            first.Start();
            first.Join();
            other.Join();
            return failed ? throw new InvalidOperationException("Windows didn't let a thread be tied to a core.") : result;
        }
        finally { NativeMemory.AlignedFree(box); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern void* VirtualAlloc(void* at, nuint size, uint type, uint protect);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool VirtualFree(void* at, nuint size, uint type);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateWaitableTimerExW(IntPtr security, string? name, uint flags, uint access);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetWaitableTimer(IntPtr timer, ref long due, int period, IntPtr routine, IntPtr arg, bool resume);
    [DllImport("kernel32.dll")] private static extern uint WaitForSingleObject(IntPtr handle, uint ms);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nuint SetThreadAffinityMask(IntPtr thread, nuint mask);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetProcessAffinityMask(IntPtr process, out ulong process_, out ulong system);
}
