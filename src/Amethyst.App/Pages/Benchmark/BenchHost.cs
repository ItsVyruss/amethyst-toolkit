using System.Windows;
using Amethyst.Core.Benchmark;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.App.Pages.Benchmark;

/// <summary>
/// The one benchmark the app runs at a time. It belongs to no page, so it goes on when you open another one; every Benchmark Lab page shows
/// it while it lasts. Used from the UI thread.
/// </summary>
public static class BenchHost
{
    private const int LiveReadings = 600; // ten minutes
    private static CancellationTokenSource? _stop;

    /// <summary>Started, moved on or finished.</summary>
    public static event Action? Changed;
    /// <summary>A session was added, changed or deleted.</summary>
    public static event Action? Saved;

    public static bool Running => _stop != null;
    public static bool Stopping => _stop?.IsCancellationRequested == true;
    public static string Title { get; private set; } = "";
    public static string Status { get; private set; } = "";
    public static double Fraction { get; private set; }
    public static string? Measured { get; private set; }
    public static string? SessionId { get; private set; }
    public static List<SensorReading> Readings { get; } = [];
    /// <summary>How the last run ended, until the next one starts.</summary>
    public static (string Text, Tone Tone)? Outcome { get; private set; }

    public static void NotifySaved() => Saved?.Invoke();
    public static void Stop() { _stop?.Cancel(); Changed?.Invoke(); }

    private static void Set(string status, double fraction) { (Status, Fraction) = (status, fraction); Changed?.Invoke(); }

    public static List<BenchSession> Sessions() => BenchStore.All(SessionId);

    /// <summary>Checks the conditions, asks when something would spoil the results, runs the tests and saves them.</summary>
    /// <param name="experiment">The comparison the session belongs to, and which side of it.</param>
    public static async Task<BenchSession?> RunAsync(Window? owner, BenchProfile profile, string name, (BenchExperiment Experiment, bool After)? experiment = null)
    {
        if (profile.Steps.Count == 0 || !Free(owner)) return null;
        var written = profile.Steps.Sum(StorageSafety.MostWritten);
        var sustained = profile.Steps.Any(s => s.TestId == "storage.sustained");
        if (written > 0 && !Dialog.Confirm(owner, sustained ? "Write a large file to the drive?" : "This run writes to a drive",
                $"It writes up to {written / 1e9:0.0} GB in all, to temporary test files that are deleted afterwards. Your own files aren't touched. Every write uses up a little of an SSD's life"
                + (sustained ? "; a sustained write test is worth doing once, not again and again." : ", so there is no need to repeat it often."), "Start", sustained ? DialogKind.Warning : DialogKind.Question)) return null;
        return await GuardedAsync(owner, profile.Name, async ct =>
        {
            Set("Reading the hardware and checking for other load", 0);
            using var sensors = await Task.Run(() => new WindowsSensors(TestedGpu(profile)), ct);
            var pc = await Task.Run(() => new BenchSetting(BenchConditions.Hardware(), BenchConditions.Environment(), [], Snapshots.ReadSettings()), ct);
            var reference = experiment is { } e ? Sessions().FirstOrDefault(s => s.Id == e.Experiment.Before.FirstOrDefault()) : null;
            var checks = await BenchConditions.CheckAsync(sensors, pc.Environment, reference, ct);
            if (checks.Where(c => c.Level == PreflightLevel.Warning).Select(c => c.Detail).ToList() is { Count: > 0 } warnings
                && !Dialog.Confirm(owner, "The results may not be reliable", "You can run it anyway. The warnings are saved with the results.", "Run anyway", DialogKind.Warning, warnings)) throw new OperationCanceledException();
            var ui = SynchronizationContext.Current!;
            var session = await new BenchRunner(new BenchProcess(), sensors).RunAsync(name, profile, pc with { Preflight = checks }, u => ui.Post(_ => Update(u), null), ct);
            // Only complete sessions count as a run of a comparison; what an aborted one has is still in the history.
            if (experiment is { } x && session.Status == SessionStatus.Completed) BenchStore.AddToExperiment(x.Experiment.Id, session.Id, x.After);
            var bad = session.Results.Count(r => r.Status is ResultStatus.Failed or ResultStatus.Unsupported);
            Outcome = session.Status switch
            {
                SessionStatus.Completed => ($"{profile.Name} finished. The results are saved.", Tone.Ok),
                SessionStatus.Cancelled => ("Stopped. What was finished is saved.", Tone.Neutral),
                _ => ($"{bad} of {session.Results.Count} tests gave no result. The reason is given with each." + (experiment != null ? " The session doesn't count for the comparison." : ""), Tone.Warn),
            };
            return session;
        });
    }

    /// <summary>Records a game, or whatever else makes a capture, as a session.</summary>
    public static Task<BenchSession?> CaptureAsync(Window? owner, string title, string name, int seconds, Func<CancellationToken, Task<FrameCapture>> capture, bool recordedHere) => !Free(owner) ? Task.FromResult<BenchSession?>(null)
        : GuardedAsync(owner, title, async ct =>
        {
            Set("Reading the hardware", 0);
            var pc = await Task.Run(() => new BenchSetting(BenchConditions.Hardware(), BenchConditions.Environment(), [], Snapshots.ReadSettings()), ct);
            // Load on the PC is the point here, so only the power source, power plan and uptime are checked.
            pc = pc with { Preflight = (await BenchConditions.CheckAsync(new NoSensors(), pc.Environment, null, ct)).Where(c => c.Key is "battery" or "power" or "uptime").ToList() };
            using var sensors = recordedHere ? await Task.Run(() => new WindowsSensors(SystemInfoService.Collect().Gpus.MaxBy(g => g.MemoryBytes ?? 0)?.Name), ct) : null;
            Set(recordedHere ? "Recording. Go back to the game and play the part you want to measure" : "Reading the file", 0);
            var all = new List<SensorReading>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var work = capture(ct);
            while (sensors != null && await Task.WhenAny(work, Task.Delay(1000, CancellationToken.None)) != work)
                if (await Task.Run(() => sensors.Read(clock.Elapsed.TotalSeconds), CancellationToken.None) is { } r) { all.Add(r); Live(r); }
            var c = await work;
            // The prompt for administrator rights and the countdown come first, so only the last stretch belongs to the recording.
            var session = await Task.Run(() => BenchRunner.FromCapture(c, name, pc, all.TakeLast((int)Math.Min(seconds, c.FrameMs.Sum() / 1000)).ToList(), recordedHere), CancellationToken.None);
            Outcome = ($"{c.FrameMs.Count:#,0} frames were read and saved.", Tone.Ok);
            return session;
        });

    /// <summary>The card whose sensors belong to the run: the one chosen for its tests, or else the one with the most memory, which tests use by default.</summary>
    private static string? TestedGpu(BenchProfile p) => p.Steps.FirstOrDefault(s => s.Adapter != null)?.Adapter is { } i ? GpuBench.Adapters().Where(a => a.Compatible).ElementAtOrDefault(i)?.Name
        : SystemInfoService.Collect().Gpus.MaxBy(g => g.MemoryBytes ?? 0)?.Name;

    private sealed class NoSensors : ISensorSource { public SensorReading? Read(double at) => null; public void Dispose() { } }

    private static bool Free(Window? owner)
    {
        var why = Running ? "A benchmark is already running. Two at once would spoil both." : ScanRunner.Running ? "PC Checker is scanning. Wait for it to finish, as it would take part in the results." : null;
        if (why != null) Dialog.Show(owner, "Not now", why);
        return why == null;
    }

    private static async Task<BenchSession?> GuardedAsync(Window? owner, string title, Func<CancellationToken, Task<BenchSession>> run)
    {
        var stop = _stop = new CancellationTokenSource();
        (Title, Status, Fraction, Measured, Outcome, SessionId) = (title, "", 0, null, null, null);
        Readings.Clear();
        Changed?.Invoke();
        try
        {
            using var turn = BenchRunner.TakeTurn();
            return await run(stop.Token);
        }
        catch (OperationCanceledException) { Outcome = ("Stopped. Nothing was saved.", Tone.Neutral); }
        catch (Exception ex) when (ex is BenchBusyException or Amethyst.Core.Elevation.ElevationCancelledException) { Outcome = (ex.Message, Tone.Neutral); }
        catch (Exception ex) { Log.Error("Benchmark", ex); Outcome = ("It couldn't be finished: " + ex.Message, Tone.Bad); }
        finally
        {
            _stop = null;
            SessionId = null;
            stop.Dispose();
            Changed?.Invoke();
            Saved?.Invoke();
        }
        return null;
    }

    private static void Update(BenchUpdate u)
    {
        if (!Running) return; // posted just before the end
        SessionId = u.Session.Id;
        if (u.Live != null) { Live(u.Live); return; }
        if (u.Progress is not { } p) return;
        if (p.Value is { } v && p.Unit.Length > 0) Measured = BenchCompare.Format(v, p.Unit);
        Set($"Test {u.Step + 1} of {u.Steps}, {u.Test}: {p.Phase}", (u.Step + p.Fraction) / u.Steps);
    }

    private static void Live(SensorReading r)
    {
        Readings.Add(r);
        if (Readings.Count > LiveReadings) Readings.RemoveAt(0);
        Changed?.Invoke();
    }
}
