using Amethyst.Core.Checkup;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;

namespace Amethyst.App;

/// <summary>
/// The one scan the app runs at a time. It belongs to no page, so it goes on when you open another one. It runs only when started,
/// and nothing of it stays behind afterwards but the report. Used from the UI thread.
/// </summary>
public static class ScanRunner
{
    private static CancellationTokenSource? _stop;
    private static ScanReport? _last;
    private static bool _loaded;

    /// <summary>Started, moved on or finished.</summary>
    public static event Action? Changed;

    public static bool Running => _stop != null;
    public static JobProgress? Progress { get; private set; }
    public static string? Error { get; private set; }
    /// <summary>When the last scan of this session finished, so the button can say so for a moment.</summary>
    public static DateTime? JustFinished { get; private set; }

    /// <summary>The last report, from this session or saved by an earlier one.</summary>
    public static ScanReport? Last
    {
        get
        {
            if (!_loaded) { _loaded = true; try { _last = PcScan.Last(); } catch (Exception ex) { Log.Warn("Saved scan: " + ex.Message); } }
            return _last;
        }
    }

    public static async Task StartAsync()
    {
        if (Running) return;
        var stop = _stop = new CancellationTokenSource();
        Progress = null;
        Error = null;
        Changed?.Invoke();
        var progress = new Progress<JobProgress>(p => { if (_stop != stop) return; Progress = p; Changed?.Invoke(); });
        try
        {
            await BundledPlaybooks.Ready; // instant except on a fresh copy's first start
            _last = await Task.Run(() => PcScan.Run(progress, stop.Token), stop.Token);
            _loaded = true;
            JustFinished = DateTime.Now;
            Log.Info($"Scan: {_last.Items.Count()} checks in {_last.Seconds:0.0} s");
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Error("Scan", ex); Error = "The scan couldn't be finished: " + ex.Message; }
        finally { _stop = null; stop.Dispose(); }
        Changed?.Invoke();
    }

    public static void Cancel() => _stop?.Cancel();
}
