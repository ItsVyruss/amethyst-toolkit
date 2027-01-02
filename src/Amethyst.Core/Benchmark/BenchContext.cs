using System.Diagnostics;

namespace Amethyst.Core.Benchmark;

/// <summary>What a running test reports: how far it is, what it is doing and, when there is one, the value it just measured.</summary>
public sealed record BenchProgress(double Fraction, string Phase, double? Value = null, string Unit = "");

/// <summary>The PC can't run a test. Not a failure: the reason is shown and the rest of the run goes on.</summary>
public sealed class BenchUnsupportedException(string message) : Exception(message);

/// <summary>A workload gave a wrong answer, which its hardware should never do.</summary>
public sealed class BenchWrongResultException(string message) : Exception(message);

/// <summary>What an engine gets to work with.</summary>
public sealed class BenchContext(BenchStep step, Action<BenchProgress> report, CancellationToken ct)
{
    public BenchStep Step { get; } = BenchCatalog.Clamp(step);
    public CancellationToken Token => ct;
    public int Repeats => Step.Repeats!.Value;
    public double Seconds => Step.Seconds!.Value;
    private int _done, _total = 1;
    private string _phase = "";

    public void Plan(int measurements) => (_done, _total) = (0, Math.Max(1, measurements));

    public void Phase(string phase)
    {
        ct.ThrowIfCancellationRequested();
        _phase = phase;
        report(new(Math.Min(1, (double)_done / _total), phase));
    }

    public void Measured(double value, string unit)
    {
        _done++;
        report(new(Math.Min(1, (double)_done / _total), _phase, value, unit));
    }

    /// <summary>Progress within one long measurement.</summary>
    public void Within(double fraction, double? value = null, string unit = "") => report(new(Math.Clamp((_done + fraction) / _total, 0, 1), _phase, value, unit));

    public BenchResult NewResult()
    {
        var t = BenchCatalog.Find(Step.TestId)!;
        return new BenchResult { TestId = t.Id, Category = t.Category, Title = t.Title, EngineVersion = t.Version };
    }
}

/// <summary>Maps each test to the code that runs it.</summary>
public static class BenchEngines
{
    public static BenchResult Run(BenchStep step, Action<BenchProgress> report, CancellationToken ct)
    {
        var ctx = new BenchContext(step, report, ct);
        var sw = Stopwatch.StartNew();
        BenchResult r;
        try
        {
            r = ctx.Step.TestId.Split('.')[0] switch
            {
                "cpu" => CpuBench.Run(ctx),
                "memory" => MemoryBench.Run(ctx),
                "storage" => StorageBench.Run(ctx),
                "gpu" => GpuBench.Run(ctx),
                "system" or "latency" => LatencyBench.Run(ctx),
                _ => throw new BenchUnsupportedException("This version can't run that test."),
            };
            r.Status = ResultStatus.Completed;
        }
        catch (OperationCanceledException) { r = Ended(ctx, ResultStatus.Cancelled, "Stopped before it finished."); }
        catch (BenchUnsupportedException ex) { r = Ended(ctx, ResultStatus.Unsupported, ex.Message); }
        catch (Exception ex) { Infrastructure.Log.Error("Benchmark " + step.TestId, ex); r = Ended(ctx, ResultStatus.Failed, ex.Message); }
        r.Seconds = sw.Elapsed.TotalSeconds;
        return r;
    }

    private static BenchResult Ended(BenchContext ctx, ResultStatus status, string message)
    {
        var r = ctx.NewResult();
        (r.Status, r.Message) = (status, message);
        return r;
    }
}
