using System.Diagnostics;
using System.IO.Compression;
using System.Numerics;
using System.Text;
using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

internal static class CpuBench
{
    /// <summary>
    /// What 1,000 points stand for, in units of work per second and thread. Chosen once, not taken from a particular PC. They
    /// only turn two rates into one number; changing them would need a new test version.
    /// </summary>
    private const double IntegerReference = 2000, FloatReference = 5000;

    public static BenchResult Run(BenchContext x) => x.Step.TestId switch
    {
        "cpu.single" => Mixed(x, 1),
        "cpu.multi" => Mixed(x, Environment.ProcessorCount),
        "cpu.compression" => Compression(x),
        "cpu.memory" => Updates(x),
        "cpu.sustained" => Sustained(x),
        _ => throw new BenchUnsupportedException("This version can't run that test."),
    };

    private static BenchResult New(BenchContext x, string threads)
    {
        var r = x.NewResult();
        r.Config["Threads"] = threads;
        r.Config["Seconds"] = x.Seconds.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
        // The compiler that turns the workload into machine code is part of what is measured.
        r.Config["Runtime"] = System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription;
        r.Config["Vector width"] = Vector<byte>.Count * 8 + " bits";
        return r;
    }

    /// <summary>
    /// Runs a workload on a number of threads that start together, and returns the units per second added up over them. Each thread's
    /// rate covers its own whole units, so nothing is lost at the end.
    /// </summary>
    /// <param name="make">Called on each thread to prepare it; returns the work, whose result has to be 0 when it was correct.</param>
    internal static double Rate(int threads, double seconds, Func<int, Func<bool>> make, CancellationToken ct)
    {
        var rates = new double[threads];
        Exception? error = null;
        using var ready = new Barrier(threads);
        var stop = new CancellationTokenSource();
        void Body(int i)
        {
            var joined = false;
            try
            {
                var work = make(i);
                ready.SignalAndWait(ct);
                joined = true;
                long units = 0;
                var start = Stopwatch.GetTimestamp();
                double elapsed;
                do
                {
                    if (!work()) throw new BenchWrongResultException("The processor gave a wrong answer to a calculation with a known result. That points to an unstable overclock, undervolt or memory setting, or to a hardware fault.");
                    units++;
                    elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
                } while (elapsed < seconds && !ct.IsCancellationRequested && !stop.IsCancellationRequested);
                rates[i] = units / elapsed;
            }
            catch (Exception ex)
            {
                Interlocked.CompareExchange(ref error, ex, null);
                stop.Cancel();
                if (!joined) try { ready.RemoveParticipant(); } catch (InvalidOperationException) { }
            }
        }
        var all = Enumerable.Range(0, threads).Select(i => new Thread(() => Body(i)) { IsBackground = true, Name = "Benchmark " + i }).ToList();
        foreach (var t in all) t.Start();
        foreach (var t in all) t.Join();
        stop.Dispose();
        ct.ThrowIfCancellationRequested();
        if (error != null) throw error is BenchWrongResultException or OutOfMemoryException ? error : new InvalidOperationException(error.Message, error);
        return rates.Sum();
    }

    private static Func<int, Func<bool>> Integer(ulong expected) => _ => { var k = new CpuKernels(); return () => k.Integer() == expected; };
    private static Func<int, Func<bool>> Float(ulong expected) => _ => { var k = new CpuKernels(); return () => k.FloatingPoint() == expected; };

    private static (ulong Integer, ulong Float) Expected()
    {
        var k = new CpuKernels();
        var r = (k.Integer(), k.FloatingPoint());
        if (k.Primes != 6542 || r.Item1 == 0) throw new BenchWrongResultException("The processor found a wrong number of primes below 65,536. That points to an unstable setting or a hardware fault.");
        return r;
    }

    private static BenchResult Mixed(BenchContext x, int threads)
    {
        var r = New(x, threads.ToString());
        var multi = threads > 1;
        x.Plan(x.Repeats * 2 + (multi ? 2 : 0));
        var (i, f) = Expected();
        x.Phase("Warming up");
        Rate(threads, Math.Min(1, x.Seconds), Integer(i), x.Token);
        List<double> integer = [], real = [], score = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Integer work, {n + 1} of {x.Repeats}");
            integer.Add(Rate(threads, x.Seconds, Integer(i), x.Token));
            x.Measured(integer[^1], "units/s");
            x.Phase($"Floating-point work, {n + 1} of {x.Repeats}");
            real.Add(Rate(threads, x.Seconds, Float(f), x.Token));
            x.Measured(real[^1], "units/s");
            score.Add(Score(integer[^1], real[^1]));
        }
        r.Add("score", "Score", "points", MetricBetter.Higher, score, primary: true, source: MetricSource.Derived);
        r.Add("integer", "Integer", "units/s", MetricBetter.Higher, integer, primary: true);
        r.Add("float", "Floating point", "units/s", MetricBetter.Higher, real, primary: true);
        r.Add("time", "Time per integer and floating-point unit", "ms", MetricBetter.Lower, integer.Zip(real, (a, b) => 1000.0 * threads / a + 1000.0 * threads / b), source: MetricSource.Derived);
        if (multi)
        {
            x.Phase("One thread, for the scaling");
            var one = Rate(1, x.Seconds, Integer(i), x.Token);
            x.Measured(one, "units/s");
            var oneFloat = Rate(1, x.Seconds, Float(f), x.Token);
            x.Measured(oneFloat, "units/s");
            r.Add("scaling", "Scaling over one thread", "×", MetricBetter.Neither, score.Select(s => s / Score(one, oneFloat)), source: MetricSource.Derived);
        }
        return r;
    }

    internal static double Score(double integer, double real) => 1000 * BenchStats.GeoMean([integer / IntegerReference, real / FloatReference]);

    // ---------- Compression ----------

    /// <summary>Text made of common words in a fixed random order: it compresses about as well as ordinary text and is the same everywhere.</summary>
    internal static byte[] Text(int bytes, int seed)
    {
        string[] words = "the of and to in is that it was for on are with as his they at be this from have or by one had not but what all were when we there can an your which their said if do will each about how up out them then she many some so these would other into has more her two like him see time could no make than first been its who now people my made over did down only way find use may water long little very after words called just where most know".Split(' ');
        var random = new Random(seed);
        var sb = new StringBuilder(bytes + 32);
        while (sb.Length < bytes)
        {
            sb.Append(words[(int)(words.Length * Math.Pow(random.NextDouble(), 1.7))]);
            sb.Append(random.Next(12) == 0 ? ".\n" : " ");
            if (random.Next(25) == 0) sb.Append(random.Next(100000)).Append(' ');
        }
        return Encoding.ASCII.GetBytes(sb.ToString(0, bytes));
    }

    internal static int Compress(byte[] input, byte[] output)
    {
        using var target = new MemoryStream(output);
        using (var z = new ZLibStream(target, CompressionLevel.Optimal, leaveOpen: true)) z.Write(input);
        return (int)target.Position;
    }

    internal static bool Decompress(byte[] packed, int length, byte[] output, byte[] expected)
    {
        using var z = new ZLibStream(new MemoryStream(packed, 0, length), CompressionMode.Decompress);
        z.ReadExactly(output);
        return z.ReadByte() < 0 && output.AsSpan().SequenceEqual(expected);
    }

    private static BenchResult Compression(BenchContext x)
    {
        const int size = 4_000_000;
        var all = Environment.ProcessorCount;
        var r = New(x, $"1 and {all}");
        x.Plan(x.Repeats * 4);
        x.Phase("Preparing");
        var text = Text(size, 1);
        var packed = new byte[size + size / 100 + 1024];
        var length = Compress(text, packed);
        r.Details["Compressed to"] = $"{100.0 * length / size:0.0}% of the size";
        Func<bool> Pack(int _) { var o = new byte[packed.Length]; return () => Compress(text, o) == length; }
        Func<bool> Unpack(int _) { var o = new byte[size]; return () => Decompress(packed, length, o, text); }
        Rate(all, 0.5, Unpack, x.Token);
        List<double> c1 = [], d1 = [], cn = [], dn = [];
        for (var n = 0; n < x.Repeats; n++)
            foreach (var (list, threads, work, name) in new (List<double>, int, Func<int, Func<bool>>, string)[] { (c1, 1, Pack, "Compressing, one thread"), (d1, 1, Unpack, "Decompressing, one thread"), (cn, all, Pack, "Compressing, all threads"), (dn, all, Unpack, "Decompressing, all threads") })
            {
                x.Phase($"{name}, {n + 1} of {x.Repeats}");
                list.Add(Rate(threads, x.Seconds, work, x.Token) * size / 1e6);
                x.Measured(list[^1], "MB/s");
            }
        r.Add("compressAll", "Compress, all threads", "MB/s", MetricBetter.Higher, cn, primary: true);
        r.Add("decompressAll", "Decompress, all threads", "MB/s", MetricBetter.Higher, dn, primary: true);
        r.Add("compressOne", "Compress, one thread", "MB/s", MetricBetter.Higher, c1, primary: true);
        r.Add("decompressOne", "Decompress, one thread", "MB/s", MetricBetter.Higher, d1, primary: true);
        return r;
    }

    // ---------- Random updates ----------

    private static BenchResult Updates(BenchContext x)
    {
        const int entries = 1 << 21, batch = 100_000;
        var all = Environment.ProcessorCount;
        var r = New(x, $"1 and {all}");
        r.Config["Table"] = "16 MB per thread";
        x.Plan(x.Repeats * 2);
        List<double> one = [], many = [];
        Func<bool> Work(int i)
        {
            var table = new ulong[entries];
            for (var k = 0; k < entries; k++) table[k] = (ulong)k;
            ulong seed = 88172645463325252 + (ulong)i;
            var second = false;
            return () =>
            {
                // The same updates every other time put the table back, which is then checked in a few places.
                var next = CpuKernels.Update(table, seed, batch);
                second = !second;
                if (second) return true;
                seed = next;
                for (var k = 0; k < entries; k += entries / 64) if (table[k] != (ulong)k) return false;
                return true;
            };
        }
        for (var n = 0; n < x.Repeats; n++)
            foreach (var (list, threads, name) in new[] { (one, 1, "One thread"), (many, all, "All threads") })
            {
                x.Phase($"{name}, {n + 1} of {x.Repeats}");
                list.Add(Rate(threads, x.Seconds, Work, x.Token) * batch / 1e6);
                x.Measured(list[^1], "M updates/s");
            }
        r.Add("updatesAll", "Updates, all threads", "M/s", MetricBetter.Higher, many, primary: true);
        r.Add("updatesOne", "Updates, one thread", "M/s", MetricBetter.Higher, one, primary: true);
        return r;
    }

    // ---------- Sustained ----------

    private static BenchResult Sustained(BenchContext x)
    {
        var threads = Environment.ProcessorCount;
        var r = New(x, threads.ToString());
        x.Plan(1);
        var (i, f) = Expected();
        x.Phase("All threads under load");
        var counts = new long[threads * 16]; // a cache line apart
        var rates = new List<double>();
        using var done = new CancellationTokenSource();
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(done.Token, x.Token);
        var load = Task.Factory.StartNew(() => Rate(threads, x.Seconds, t =>
        {
            var k = new CpuKernels();
            return () => { var ok = k.Integer() == i && k.FloatingPoint() == f; Volatile.Write(ref counts[t * 16], counts[t * 16] + 1); return ok; };
        }, linked.Token), TaskCreationOptions.LongRunning);
        long last = 0, at = Stopwatch.GetTimestamp();
        var begin = at;
        while (!load.Wait(1000, CancellationToken.None))
        {
            long now = Stopwatch.GetTimestamp(), sum = 0;
            for (var t = 0; t < threads; t++) sum += Volatile.Read(ref counts[t * 16]);
            var elapsed = Stopwatch.GetElapsedTime(begin, now).TotalSeconds;
            if (elapsed > x.Seconds) break; // the last second isn't a full one
            rates.Add((sum - last) / Stopwatch.GetElapsedTime(at, now).TotalSeconds);
            (last, at) = (sum, now);
            x.Within(elapsed / x.Seconds, rates[^1], "units/s");
        }
        load.GetAwaiter().GetResult();
        AddSustained(r, rates, "units/s");
        return r;
    }

    /// <summary>The rate at the start and at the end of a long run, and what share was kept.</summary>
    internal static void AddSustained(BenchResult r, List<double> perSecond, string unit)
    {
        if (perSecond.Count < 10) throw new InvalidOperationException("The run was too short to judge.");
        // The first second still has threads starting.
        var v = perSecond.Skip(1).ToList();
        var first = v.Take(Math.Max(3, v.Count / 10)).ToList();
        var last = v.TakeLast(Math.Max(3, v.Count / 5)).ToList();
        r.Add("average", "Average rate", unit, MetricBetter.Higher, [v.Average()], primary: true);
        r.Add("start", "Rate at the start", unit, MetricBetter.Higher, [first.Average()]);
        r.Add("end", "Rate at the end", unit, MetricBetter.Higher, [last.Average()], primary: true);
        r.Add("kept", "Kept under load", "%", MetricBetter.Higher, [100 * last.Average() / first.Average()], primary: true, source: MetricSource.Derived);
        r.Add("lowest", "Slowest second", unit, MetricBetter.Higher, [v.Min()]);
        r.Series.Add(new BenchSeries { Name = "Rate over time", XUnit = "s", YUnit = unit, X = Enumerable.Range(1, perSecond.Count).Select(s => (double)s).ToList(), Y = perSecond });
    }
}
