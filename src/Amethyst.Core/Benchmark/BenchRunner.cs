using System.Diagnostics;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Benchmark;

/// <summary>Another benchmark is running, in this window or in another copy of Amethyst.</summary>
public sealed class BenchBusyException() : Exception("Another benchmark is already running. Two at once would spoil both.");

/// <param name="Step">Position of the test that runs now, from 0.</param>
/// <param name="Live">The newest reading; null in updates that only carry progress.</param>
public sealed record BenchUpdate(BenchSession Session, int Step, int Steps, string Test, BenchProgress? Progress, SensorReading? Live);

/// <summary>What a session needs besides the tests: the description of this PC. Replaced in the unit tests.</summary>
public sealed record BenchSetting(BenchHardware Hardware, BenchEnvironment Environment, List<PreflightCheck> Preflight, IReadOnlyDictionary<string, string> Settings);

/// <summary>Runs a list of tests one after the other, records sensors meanwhile, and saves after every test.</summary>
public sealed class BenchRunner(IBenchExecutor executor, ISensorSource sensors)
{
    /// <summary>Between tests, for temperatures and background work to settle.</summary>
    public const double PauseSeconds = 3;
    private const int MostReadings = 900;

    internal double Pause { get; init; } = PauseSeconds;
    internal TimeSpan SensorInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Takes the one place there is for a benchmark on this PC, shared by all copies of Amethyst, or throws. Released by disposing it, and by
    /// Windows if the app ends.
    /// </summary>
    public static IDisposable TakeTurn(string name = "AmethystBenchmark")
    {
        var s = new Semaphore(1, 1, @"Local\" + name);
        if (s.WaitOne(0)) return new Turn(s);
        s.Dispose();
        throw new BenchBusyException();
    }

    private sealed class Turn(Semaphore s) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) { s.Release(); s.Dispose(); } }
    }

    public async Task<BenchSession> RunAsync(string name, BenchProfile profile, BenchSetting pc, Action<BenchUpdate> report, CancellationToken ct)
    {
        var steps = profile.Steps.Select(BenchCatalog.Clamp).ToList();
        var s = new BenchSession
        {
            Id = BenchStore.NewId(), Name = name, Started = DateTime.Now, Status = SessionStatus.Running, AppVersion = AppInfo.Version, BenchVersion = BenchCatalog.SuiteVersion,
            ProfileId = profile.Id, ProfileName = profile.Name, Hardware = pc.Hardware, Environment = pc.Environment, Preflight = pc.Preflight, Optimizations = new(pc.Settings.ToDictionary(), StringComparer.Ordinal),
        };
        BenchStore.Save(s); // so that a crash leaves a trace
        var clock = Stopwatch.StartNew();
        var all = new List<SensorReading>();
        try
        {
            for (var i = 0; i < steps.Count && !ct.IsCancellationRequested; i++)
            {
                var test = BenchCatalog.Find(steps[i].TestId)!;
                var index = i;
                void Report(BenchProgress? p, SensorReading? live) => report(new(s, index, steps.Count, test.Title, p, live));
                Report(new(0, "Starting"), null);
                var during = new List<SensorReading>();
                using var done = new CancellationTokenSource();
                var watching = WatchAsync(clock, r => { during.Add(r); Report(null, r); }, done.Token);
                BenchResult result;
                try { result = await executor.RunAsync(steps[i], p => Report(p, null), ct); }
                catch (OperationCanceledException) { result = Ended(test, ResultStatus.Cancelled, "Stopped before it finished."); }
                catch (Exception ex) { Log.Error("Benchmark " + test.Id, ex); result = Ended(test, ResultStatus.Failed, ex.Message); }
                finally { done.Cancel(); await watching; }
                result.Sensors = SensorNames.Summarise(during);
                AddPerCore(result, during);
                all.AddRange(during);
                s.Results.Add(result);
                s.Readings = SensorNames.Thin(all, MostReadings);
                BenchStore.Save(s);
                Log.Info($"Benchmark {test.Id}: {result.Status} in {result.Seconds:0.0} s");
                if (i + 1 < steps.Count && !ct.IsCancellationRequested)
                {
                    Report(new(1, "Pausing before the next test"), null);
                    try { await Task.Delay(TimeSpan.FromSeconds(Pause), ct); } catch (OperationCanceledException) { }
                }
            }
        }
        finally
        {
            s.Finished = DateTime.Now;
            s.Status = Final(s.Results, steps.Count, ct.IsCancellationRequested);
            BenchStore.Save(s);
        }
        return s;
    }

    internal static SessionStatus Final(IReadOnlyList<BenchResult> results, int wanted, bool cancelled)
    {
        var good = results.Count(r => r.Status == ResultStatus.Completed);
        if (good == wanted) return SessionStatus.Completed;
        if (cancelled) return SessionStatus.Cancelled;
        return good > 0 ? SessionStatus.Partial : SessionStatus.Failed;
    }

    private static BenchResult Ended(BenchTest t, ResultStatus status, string message) => new() { TestId = t.Id, Category = t.Category, Title = t.Title, EngineVersion = t.Version, Status = status, Message = message };

    /// <summary>Reads once a second. A sensor that fails doesn't stop the benchmark.</summary>
    private async Task WatchAsync(Stopwatch clock, Action<SensorReading> add, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(SensorInterval);
            while (await timer.WaitForNextTickAsync(ct))
                if (await Task.Run(() => sensors.Read(clock.Elapsed.TotalSeconds), CancellationToken.None) is { } r && !ct.IsCancellationRequested) add(r);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Benchmark monitoring", ex); }
    }

    /// <summary>The average clock of each hardware thread over the test, for processor tests.</summary>
    private static void AddPerCore(BenchResult r, List<SensorReading> during)
    {
        var with = during.Where(d => d.CoreMhz is { Count: > 0 }).ToList();
        if (r.Category != BenchCategory.Cpu || with.Count == 0 || with.Select(w => w.CoreMhz!.Count).Distinct().Count() > 1) return;
        var n = with[0].CoreMhz!.Count;
        r.Series.Add(new BenchSeries
        {
            Name = "Average clock of each hardware thread", XUnit = "", YUnit = "MHz", X = Enumerable.Range(0, n).Select(i => (double)i).ToList(),
            Y = Enumerable.Range(0, n).Select(i => Math.Round(with.Average(w => w.CoreMhz![i]))).ToList(), Labels = Enumerable.Range(0, n).Select(i => i.ToString()).ToList(),
        });
    }

    /// <summary>A finished session made from a recording of a game.</summary>
    public static BenchSession FromCapture(FrameCapture capture, string name, BenchSetting pc, IReadOnlyList<SensorReading> readings, bool recordedHere)
    {
        var result = capture.ToResult(BenchStore.SaveFrames(capture.FrameMs));
        foreach (var (k, v) in SensorNames.Summarise(readings)) result.Sensors[k] = v;
        if (!recordedHere) result.Details["Origin"] = "Imported. The hardware and settings listed are those of this PC when it was imported.";
        var s = new BenchSession
        {
            Id = BenchStore.NewId(), Name = name, Started = DateTime.Now, Finished = DateTime.Now, Status = SessionStatus.Completed, AppVersion = AppInfo.Version, BenchVersion = BenchCatalog.SuiteVersion, ProfileId = "game",
            ProfileName = "Game capture", Hardware = pc.Hardware, Environment = pc.Environment, Preflight = pc.Preflight, Optimizations = new(pc.Settings.ToDictionary(), StringComparer.Ordinal), Results = [result], Readings = SensorNames.Thin(readings, MostReadings),
        };
        BenchStore.Save(s);
        return s;
    }
}
