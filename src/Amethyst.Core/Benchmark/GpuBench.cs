using System.Diagnostics;
using System.Globalization;
using Amethyst.Core.Diagnostics;

namespace Amethyst.Core.Benchmark;

/// <param name="Width">Size of the picture drawn to. Smaller only in the unit tests.</param>
internal sealed record GpuWork(int Width = 1920, int Height = 1080, int CopyBytes = 128 << 20, int Groups = 1024, int FramePasses = 24, int TrianglesPerDraw = 100_000, double BatchSeconds = 0.008);

public static class GpuBench
{
    /// <summary>What 1,000 points stand for, in gigapixels and billions of triangles per second. See the note in CpuBench.</summary>
    private const double PixelReference = 10, TriangleReference = 1;
    internal const int FlopsPerThread = 256 * 64;

    public static List<GpuAdapter> Adapters() => Direct3D.Adapters();

    internal static BenchResult Run(BenchContext x)
    {
        var all = Adapters();
        var usable = all.Where(a => a.Compatible).ToList();
        if (usable.Count == 0) throw new BenchUnsupportedException(all.FirstOrDefault(a => !a.Software)?.Problem ?? "This PC has no graphics card that supports Direct3D 11.");
        // Without a choice: the one with the most memory of its own, so a laptop's fast one and not the one built into the processor.
        var a = x.Step.Adapter is { } i ? usable.ElementAtOrDefault(i) ?? throw new BenchUnsupportedException("The chosen graphics card isn't there any more.") : usable.MaxBy(u => u.DedicatedBytes)!;
        using var d = new Direct3D(a.Index);
        return Run(x, d, a.Name, new());
    }

    internal static BenchResult Run(BenchContext x, Direct3D d, string name, GpuWork w)
    {
        var r = x.NewResult();
        r.Config["Graphics card"] = name;
        r.Config["API"] = "Direct3D 11, feature level 11_0";
        r.Config["Seconds"] = x.Seconds.ToString("0.##", CultureInfo.InvariantCulture);
        switch (x.Step.TestId)
        {
            case "gpu.render": Render(x, d, w, r); break;
            case "gpu.compute": Compute(x, d, w, r); break;
            case "gpu.memory": Memory(x, d, w, r); break;
            case "gpu.frames": Frames(x, d, w, r); break;
            case "gpu.sustained": Sustained(x, d, w, r); break;
            default: throw new BenchUnsupportedException("This version can't run that test.");
        }
        if (d.VideoMemory() is { } m) { r.Details["Video memory used by the test"] = $"{m.Usage / 1048576.0:0} MB"; r.Details["Video memory Windows allows"] = $"{m.Budget / 1048576.0:0} MB"; }
        return r;
    }

    // ---------- Measuring ----------

    /// <summary>
    /// How often to repeat a piece of work so that one batch takes about 8 ms. Starts with one piece and goes up step by step: a batch that
    /// runs for two seconds would make Windows restart the driver.
    /// </summary>
    private static int Calibrate(Direct3D d, Action work, double target, CancellationToken ct)
    {
        var t = d.NewTimer();
        for (var n = 1; ; n *= 2)
        {
            double? s = null;
            // The first one includes the driver getting ready.
            for (var i = 0; i < 2; i++) { var count = n; d.Submit(t, () => { for (var k = 0; k < count; k++) work(); }); s = d.Wait(t, ct) ?? s; }
            if (s >= target / 2 || n >= 1 << 14) return s is { } x && x > 0 ? Math.Clamp((int)(n * target / x), 1, n * 4) : n;
        }
    }

    /// <summary>Keeps three batches queued, so the graphics card never waits, and returns the pieces of work per second of its own time.</summary>
    private static double Rate(Direct3D d, Action work, int perBatch, double seconds, CancellationToken ct, Action<double>? eachSecond = null)
    {
        var ring = new[] { d.NewTimer(), d.NewTimer(), d.NewTimer() };
        void Send(int i) => d.Submit(ring[i % 3], () => { for (var k = 0; k < perBatch; k++) work(); });
        for (var i = 0; i < 3; i++) Send(i);
        double busy = 0, busySecond = 0;
        long done = 0, doneSecond = 0;
        long start = Stopwatch.GetTimestamp(), second = start;
        var n = 0;
        do
        {
            if (d.Wait(ring[n % 3], ct) is { } s) { busy += s; busySecond += s; done += perBatch; doneSecond += perBatch; }
            Send(n++ % 3);
            if (eachSecond != null && Stopwatch.GetElapsedTime(second).TotalSeconds >= 1)
            {
                if (busySecond > 0) eachSecond(doneSecond / busySecond);
                (second, busySecond, doneSecond) = (Stopwatch.GetTimestamp(), 0, 0);
            }
        } while (Stopwatch.GetElapsedTime(start).TotalSeconds < seconds);
        for (var i = 0; i < 3; i++) d.Wait(ring[n++ % 3], ct);
        return busy > 0 ? done / busy : throw new InvalidOperationException("The graphics card's clock didn't give usable times.");
    }

    // ---------- Shaders ----------

    private const string DrawShaders = """
        Texture2D tex : register(t0);
        SamplerState smp : register(s0);
        struct V { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
        V Full(uint id : SV_VertexID) { V o; o.uv = float2((id << 1) & 2, id & 2); o.pos = float4(o.uv * float2(2, -2) + float2(-1, 1), 0, 1); return o; }
        float4 Shade(V i) : SV_Target
        {
            float4 c = tex.Sample(smp, i.uv * 3);
            float2 p = i.uv;
            [loop] for (uint k = 0; k < 32; k++) { p = frac(p * 1.31 + c.xy * 0.37 + 0.11); c = mad(c, 0.97, float4(p, p.yx) * 0.03); }
            c += tex.SampleLevel(smp, p, 0) * 0.25; c += tex.SampleLevel(smp, p.yx, 0) * 0.25; c += tex.SampleLevel(smp, i.uv + p * 0.01, 0) * 0.25;
            return c;
        }
        V Tiny(uint id : SV_VertexID)
        {
            uint t = id / 3, k = id % 3; V o;
            float2 at = float2((t * 7919u) % 1021u, (t * 104729u) % 1013u) / float2(1021, 1013) * 1.98 - 0.99;
            o.pos = float4(at + float2(k == 1 ? 0.004 : 0, k == 2 ? -0.006 : 0), 0, 1); o.uv = at; return o;
        }
        float4 Flat(V i) : SV_Target { return float4(i.uv, 0.5, 1); }
        """;

    private const string ComputeShader = """
        RWStructuredBuffer<float4> result : register(u0);
        cbuffer C : register(b0) { uint rounds; float3 k; };
        [numthreads(64, 1, 1)]
        void Main(uint3 id : SV_DispatchThreadID)
        {
            float4 a = float4(id.x & 1023, 1, 2, 3) * 0.001, b = a.wzyx + 0.5;
            [loop] for (uint i = 0; i < rounds; i++)
            {
                a = mad(a, k.x, b); b = mad(b, k.y, a); a = mad(a, k.x, b); b = mad(b, k.y, a);
                a = mad(a, k.x, b); b = mad(b, k.y, a); a = mad(a, k.x, b); b = mad(b, k.y, a);
            }
            result[id.x & 1023] = a + b;
        }
        """;

    private sealed record Scene(Action Full, Action Triangles);

    private static Scene Prepare(Direct3D d, GpuWork w)
    {
        IntPtr full = d.Shader(Direct3D.Stage.Vertex, DrawShaders, "Full"), tiny = d.Shader(Direct3D.Stage.Vertex, DrawShaders, "Tiny");
        IntPtr shade = d.Shader(Direct3D.Stage.Pixel, DrawShaders, "Shade"), flat = d.Shader(Direct3D.Stage.Pixel, DrawShaders, "Flat");
        var target = d.TargetView(d.Texture(w.Width, w.Height, Direct3D.BindTarget));
        var noise = new byte[1024 * 1024 * 4];
        new Random(1).NextBytes(noise);
        var texture = d.ShaderView(d.Texture(1024, 1024, Direct3D.BindShader, noise));
        var sampler = d.Sampler();
        return new(() => { d.UseGraphics(full, shade, target, w.Width, w.Height, texture, sampler); d.Draw(3); },
            () => { d.UseGraphics(tiny, flat, target, w.Width, w.Height); d.Draw(w.TrianglesPerDraw * 3); });
    }

    private static unsafe (Action Work, Func<float[]> Result) PrepareCompute(Direct3D d, GpuWork w)
    {
        var shader = d.Shader(Direct3D.Stage.Compute, ComputeShader, "Main");
        var buffer = d.Buffer(1024 * 16, Direct3D.BindUnordered, 16);
        var view = d.UnorderedView(buffer);
        var staging = d.Buffer(1024 * 16, 0, staging: true);
        // With a product of 1 the numbers turn in circles for ever: they neither grow without end nor fade to zero.
        float[] c = [BitConverter.Int32BitsToSingle(FlopsPerThread / 64), -1.25f, -0.8f, 0];
        IntPtr constants;
        fixed (float* p = c) constants = d.Buffer(16, Direct3D.BindConstant, data: p);
        return (() => { d.UseCompute(shader, view, constants); d.Dispatch(w.Groups); }, () => { d.Copy(staging, buffer); return d.Fetch<float>(staging, 4096); });
    }

    // ---------- Tests ----------

    private static void Render(BenchContext x, Direct3D d, GpuWork w, BenchResult r)
    {
        r.Config["Picture"] = $"{w.Width}×{w.Height}";
        r.Config["Triangles per draw"] = w.TrianglesPerDraw.ToString();
        x.Plan(x.Repeats * 2);
        x.Phase("Preparing");
        var scene = Prepare(d, w);
        int full = Calibrate(d, scene.Full, w.BatchSeconds, x.Token), triangles = Calibrate(d, scene.Triangles, w.BatchSeconds, x.Token);
        Rate(d, scene.Full, full, Math.Min(1, x.Seconds), x.Token); // lets the clock come up
        List<double> pixels = [], tri = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Shading pixels, {n + 1} of {x.Repeats}");
            pixels.Add(Rate(d, scene.Full, full, x.Seconds, x.Token) * w.Width * w.Height / 1e9);
            x.Measured(pixels[^1], "Gpixels/s");
            x.Phase($"Drawing triangles, {n + 1} of {x.Repeats}");
            tri.Add(Rate(d, scene.Triangles, triangles, x.Seconds, x.Token) * w.TrianglesPerDraw / 1e9);
            x.Measured(tri[^1], "G/s");
        }
        r.Add("score", "Score", "points", MetricBetter.Higher, pixels.Zip(tri, (p, t) => 1000 * BenchStats.GeoMean([p / PixelReference, t / TriangleReference])), primary: true, source: MetricSource.Derived);
        r.Add("pixels", "Pixels shaded", "Gpixels/s", MetricBetter.Higher, pixels, primary: true);
        r.Add("triangles", "Triangles drawn", "billion/s", MetricBetter.Higher, tri, primary: true);
    }

    private static void Compute(BenchContext x, Direct3D d, GpuWork w, BenchResult r)
    {
        x.Plan(x.Repeats);
        x.Phase("Preparing");
        var (work, result) = PrepareCompute(d, w);
        var batch = Calibrate(d, work, w.BatchSeconds, x.Token);
        var expected = Valid(result());
        Rate(d, work, batch, Math.Min(1, x.Seconds), x.Token);
        List<double> rate = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Arithmetic, {n + 1} of {x.Repeats}");
            rate.Add(Rate(d, work, batch, x.Seconds, x.Token) * w.Groups * 64.0 * FlopsPerThread / 1e12);
            Same(expected, result());
            x.Measured(rate[^1], "TFLOPS");
        }
        r.Add("single", "Single precision", "TFLOPS", MetricBetter.Higher, rate, primary: true);
    }

    private static float[] Valid(float[] v) => v.All(float.IsFinite) && v.Any(x => x != 0) ? v : throw new BenchWrongResultException("The graphics card gave results that aren't valid numbers. Check overclocks and the driver.");

    private static void Same(float[] expected, float[] now)
    {
        if (!expected.AsSpan().SequenceEqual(now)) throw new BenchWrongResultException("The graphics card gave different answers to the same calculation. That points to an unstable overclock or undervolt, or to a hardware fault.");
    }

    private static unsafe void Memory(BenchContext x, Direct3D d, GpuWork w, BenchResult r)
    {
        r.Config["Buffer"] = w.CopyBytes / 1048576.0 + " MB";
        if (d.VideoMemory() is { } m && m.Budget - m.Usage < 4L * w.CopyBytes) throw new BenchUnsupportedException("Less than 512 MB of video memory is free, which the copy test needs. Close programs that use the graphics card.");
        x.Plan(x.Repeats);
        x.Phase("Preparing");
        IntPtr a = d.Buffer(w.CopyBytes, Direct3D.BindShader | Direct3D.BindUnordered, 16), b = d.Buffer(w.CopyBytes, Direct3D.BindShader | Direct3D.BindUnordered, 16);
        // Back and forth, so the source is always something that was written.
        void Work() { d.Copy(b, a); d.Copy(a, b); }
        var batch = Calibrate(d, Work, w.BatchSeconds, x.Token);
        Rate(d, Work, batch, Math.Min(1, x.Seconds), x.Token);
        List<double> copy = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Copying, {n + 1} of {x.Repeats}");
            copy.Add(Rate(d, Work, batch, x.Seconds, x.Token) * 2.0 * w.CopyBytes / 1e9);
            x.Measured(copy[^1], "GB/s");
        }
        r.Add("copy", "Copy", "GB/s", MetricBetter.Higher, copy, primary: true);
        r.Add("traffic", "Read and written together", "GB/s", MetricBetter.Higher, copy.Select(c => 2 * c), source: MetricSource.Derived);
    }

    private static void Frames(BenchContext x, Direct3D d, GpuWork w, BenchResult r)
    {
        r.Config["Picture"] = $"{w.Width}×{w.Height}";
        r.Config["Frame"] = $"{w.FramePasses} full-screen passes and one unit of integer work";
        x.Plan(x.Repeats);
        x.Phase("Preparing");
        var scene = Prepare(d, w);
        var cpu = new CpuKernels();
        var timer = d.NewTimer();
        double Frame()
        {
            var t = Stopwatch.GetTimestamp();
            cpu.Integer();
            d.Submit(timer, () => { for (var i = 0; i < w.FramePasses; i++) scene.Full(); });
            d.Wait(timer, x.Token);
            return Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        }
        var warm = Stopwatch.GetTimestamp();
        do Frame(); while (Stopwatch.GetElapsedTime(warm).TotalSeconds < Math.Min(1, x.Seconds));
        List<double> average = [], p99 = [], jitter = [], last = [];
        for (var n = 0; n < x.Repeats; n++)
        {
            x.Phase($"Frames, {n + 1} of {x.Repeats}");
            last = [];
            var start = Stopwatch.GetTimestamp();
            do last.Add(Frame()); while (Stopwatch.GetElapsedTime(start).TotalSeconds < x.Seconds);
            if (last.Count < 2) throw new InvalidOperationException("The graphics card is too slow for this test.");
            average.Add(last.Average());
            p99.Add(BenchStats.Percentile(last.Order().ToList(), 99));
            jitter.Add(Enumerable.Range(1, last.Count - 1).Average(i => Math.Abs(last[i] - last[i - 1])));
            x.Measured(average[^1], "ms");
        }
        r.Add("average", "Average frame time of this loop", "ms", MetricBetter.Lower, average, primary: true);
        r.Add("p99", "99% of frames within", "ms", MetricBetter.Lower, p99, primary: true);
        r.Add("jitter", "Average change from frame to frame", "ms", MetricBetter.Lower, jitter);
        var shown = last.Take(600).ToList();
        r.Series.Add(new BenchSeries { Name = "Frame times, last repeat", XUnit = "frame", YUnit = "ms", X = Enumerable.Range(1, shown.Count).Select(i => (double)i).ToList(), Y = shown });
    }

    private static void Sustained(BenchContext x, Direct3D d, GpuWork w, BenchResult r)
    {
        x.Plan(1);
        x.Phase("Preparing");
        var (work, result) = PrepareCompute(d, w);
        var batch = Calibrate(d, work, w.BatchSeconds, x.Token);
        var expected = Valid(result());
        x.Phase("Graphics card under load");
        var rates = new List<double>();
        var start = Stopwatch.GetTimestamp();
        Rate(d, work, batch, x.Seconds, x.Token, v =>
        {
            rates.Add(v * w.Groups * 64.0 * FlopsPerThread / 1e12);
            x.Within(Stopwatch.GetElapsedTime(start).TotalSeconds / x.Seconds, rates[^1], "TFLOPS");
        });
        Same(expected, result());
        CpuBench.AddSustained(r, rates, "TFLOPS");
    }
}
