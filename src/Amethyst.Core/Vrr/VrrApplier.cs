using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Vrr;

/// <summary>
/// Writes driver values, or restarts the driver. The job only names a card and values: the worker finds the card's key,
/// checks the driver and the values again, and refuses the whole job if anything isn't as the preview showed it.
/// </summary>
public sealed class VrrApplyJob : OperationJob
{
    public string GpuInstanceId { get; set; } = "";
    /// <summary>The driver the preview was made for.</summary>
    public string DriverVersion { get; set; } = "";
    public List<VrrChange> Changes { get; set; } = [];
    /// <summary>The user was told that this driver wasn't analysed, and agreed.</summary>
    public bool AcceptUntested { get; set; }
    public bool RestartDriver { get; set; }
}

/// <summary>Puts values back as a backup has them: all of them, or only the named ones.</summary>
public sealed class VrrRestoreJob : OperationJob
{
    public string GpuInstanceId { get; set; } = "";
    public string BackupId { get; set; } = "";
    public List<string> Names { get; set; } = [];
    public bool RestartDriver { get; set; }
}

/// <summary>Nothing was written, and this is why.</summary>
public sealed class VrrRefusedException(string message) : Exception(message);

public static class VrrApplier
{
    /// <summary>How long a restarted adapter gets to come back.</summary>
    private static readonly TimeSpan StartLimit = TimeSpan.FromSeconds(30), StartPoll = TimeSpan.FromMilliseconds(500);

    public static async Task<VrrRun> ApplyAsync(IVrrSystem sys, VrrApplyJob job, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        if (job.Changes.Count == 0 && !job.RestartDriver) throw new VrrRefusedException("There is nothing to change.");
        var gpu = Target(sys, job.GpuInstanceId);
        if (gpu.DriverVersion != job.DriverVersion)
            throw new VrrRefusedException($"The graphics driver changed from {job.DriverVersion} to {gpu.DriverVersion} since the preview. Nothing was written; look at the preview again.");
        if (!gpu.Running && job.Changes.Any(c => c.To != null)) throw new VrrRefusedException("Windows reports a problem with this card or has it turned off. Restore earlier values instead, or check Device Manager.");
        if (job.Changes.Select(c => c.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != job.Changes.Count)
            throw new VrrRefusedException("The same value is listed twice.");

        var before = Capture(sys, gpu);
        // Removing a value only ever returns to the driver's default, so the driver doesn't have to know it.
        var compatibility = job.Changes.Any(c => c.To != null) ? VrrState.Compatibility(sys, gpu) : null;
        foreach (var c in job.Changes)
        {
            var title = VrrCatalog.TitleOf(c.Name);
            if (!before.TryGetValue(c.Name, out var was)) throw new VrrRefusedException($"{c.Name} is not a setting Amethyst manages.");
            var stored = VrrStored.From(was);
            if (stored.Foreign) throw new VrrRefusedException($"{title}: the registry holds something the driver doesn't read. Amethyst leaves it alone.");
            if (stored.Value != c.From) throw new VrrRefusedException($"{title} changed since the preview. Nothing was written; look at the preview again.");
            if (VrrCatalog.Problem(c.Name, stored.Value, c.To) is { } why) throw new VrrRefusedException(why);
            if (c.To == null) continue;
            if (!compatibility!.CanWrite(c.Name)) throw new VrrRefusedException($"{title}: {VrrCompatibility.Label(compatibility.Of(c.Name)).ToLowerInvariant()} ({gpu.DriverVersion}). {compatibility.Problem}".TrimEnd());
            if (compatibility.Of(c.Name) == VrrSupport.Untested && !job.AcceptUntested) throw new VrrRefusedException($"{title} is untested on driver {gpu.DriverVersion}, and that wasn't accepted.");
        }
        var kind = job.Changes.Count == 0 ? VrrRunKind.Restart : VrrRunKind.Change;
        return await RunAsync(sys, gpu, kind, job.Title, before, job.Changes.Select(c => (before[c.Name], Target: Wanted(before[c.Name], c.To))).ToList(), job.RestartDriver, progress, ct);
    }

    public static async Task<VrrRun> RestoreAsync(IVrrSystem sys, VrrRestoreJob job, IProgress<JobProgress>? progress = null, CancellationToken ct = default)
    {
        var backup = VrrStore.Load(job.BackupId) ?? throw new VrrRefusedException("This backup doesn't exist any more or can't be read.");
        if (!string.Equals(backup.GpuInstanceId, job.GpuInstanceId, StringComparison.OrdinalIgnoreCase)) throw new VrrRefusedException("This backup is from another graphics card.");
        var gpu = Target(sys, job.GpuInstanceId);
        var now = Capture(sys, gpu);
        var work = new List<(RegistrySnapshot, RegistrySnapshot Target)>();
        foreach (var saved in backup.Before.Where(b => job.Names.Count == 0 || job.Names.Contains(b.Name, StringComparer.OrdinalIgnoreCase)))
        {
            // Only names from the list, and only what a driver value can look like. The place is the card's key as it is
            // now: a driver reinstall can give it another number, and the file isn't trusted to say where to write.
            if (!now.TryGetValue(saved.Name, out var current)) throw new VrrRefusedException($"The backup holds {saved.Name}, which Amethyst doesn't manage.");
            if (VrrStored.From(saved).Foreign || VrrStored.From(current).Foreign)
            {
                if (SameData(saved, current)) continue;
                throw new VrrRefusedException($"{VrrCatalog.TitleOf(saved.Name)}: one of the two values isn't a number the driver reads, so Amethyst leaves it alone.");
            }
            if (!SameData(saved, current)) work.Add((current, new RegistrySnapshot { Path = gpu.KeyPath, Name = current.Name, Existed = saved.Existed, Kind = saved.Kind, Data = saved.Data }));
        }
        if (job.Names.FirstOrDefault(n => !backup.Before.Any(b => b.Name.Equals(n, StringComparison.OrdinalIgnoreCase))) is { } missing) throw new VrrRefusedException($"The backup doesn't contain {missing}.");
        if (work.Count == 0) throw new VrrRefusedException("Everything is already as this backup has it.");
        return await RunAsync(sys, gpu, VrrRunKind.Restore, job.Title, now, work, job.RestartDriver, progress, ct);
    }

    private static VrrGpu Target(IVrrSystem sys, string instanceId)
    {
        var gpu = VrrAdapters.Find(sys).FirstOrDefault(g => string.Equals(g.InstanceId, instanceId, StringComparison.OrdinalIgnoreCase))
                  ?? throw new VrrRefusedException("This NVIDIA graphics card isn't in the PC any more.");
        return gpu.Problem == null ? gpu : throw new VrrRefusedException(gpu.Problem);
    }

    private static Dictionary<string, RegistrySnapshot> Capture(IVrrSystem sys, VrrGpu gpu) =>
        VrrCatalog.ValueNames.ToDictionary(n => n, n => sys.Read(gpu.KeyPath, n), StringComparer.OrdinalIgnoreCase);

    private static RegistrySnapshot Wanted(RegistrySnapshot at, uint? value) => new()
    {
        Path = at.Path, Name = at.Name, Existed = value != null, Kind = value == null ? null : "dword",
        Data = value?.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };

    private static bool SameData(RegistrySnapshot a, RegistrySnapshot b) => a.Existed == b.Existed && (!a.Existed || a.Kind == b.Kind && a.Data == b.Data);

    private static async Task<VrrRun> RunAsync(IVrrSystem sys, VrrGpu gpu, VrrRunKind kind, string title, Dictionary<string, RegistrySnapshot> before,
        List<(RegistrySnapshot Was, RegistrySnapshot Target)> work, bool restart, IProgress<JobProgress>? progress, CancellationToken ct)
    {
        var run = new VrrRun
        {
            Id = VrrStore.NewId(), Kind = kind, Title = title, GpuInstanceId = gpu.InstanceId, GpuName = gpu.Name, KeyPath = gpu.KeyPath,
            DriverVersion = gpu.DriverVersion ?? "", AppVersion = AppInfo.Version, Before = before.Values.ToList(),
            Restart = restart ? VrrRestartState.Pending : VrrRestartState.NotAsked,
            Entries = work.Select(w => new VrrRunEntry { Name = w.Was.Name, From = VrrStored.From(w.Was).Value, To = VrrStored.From(w.Target).Value }).ToList(),
        };
        // On disk before the first write. If this fails it throws, and nothing has been changed.
        ct.ThrowIfCancellationRequested();
        progress?.Report(new JobProgress(0, 0, "Saving the current values…"));
        VrrStore.Save(run);

        progress?.Report(new JobProgress(0, 0, "Writing the driver settings…"));
        var ok = Write(sys, run, work);
        if (!ok || !restart)
        {
            if (!ok && restart) { run.Restart = VrrRestartState.NotAsked; run.RestartMessage = "The driver wasn't restarted, because the values couldn't all be written."; }
            return Finish(run);
        }
        try { VrrStore.Save(run); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("The G-SYNC change record couldn't be updated", ex); }

        // From here on it can't be cancelled: stopping halfway could leave the card off, and skip putting the values back.
        progress?.Report(new JobProgress(0, 0, "Restarting the display driver. Screens go black for a moment…"));
        var (state, message) = await RestartAsync(sys, gpu.InstanceId);
        (run.Restart, run.RestartMessage) = (state, message);
        if (state == VrrRestartState.Failed && run.Applied > 0 && !sys.IsRunning(gpu.InstanceId))
        {
            // The card didn't come back with the new values. Nobody can click Restore on a black screen, so go back now.
            progress?.Report(new JobProgress(0, 0, "The card didn't come back. Restoring the previous values…"));
            var undone = Undo(sys, run, work);
            var (again, second) = await RestartAsync(sys, gpu.InstanceId);
            run.Restart = again == VrrRestartState.Failed ? VrrRestartState.Failed : again;
            run.RestartMessage = $"{message} {(undone ? "The previous values were put back" : "Some previous values couldn't be put back")}, and {(again == VrrRestartState.Failed ? "a second restart failed too: " + second : "the driver started again.")}";
        }
        return Finish(run);
    }

    private static VrrRun Finish(VrrRun run)
    {
        run.Finished = DateTime.Now;
        // The values are written by now. Losing the final status must not turn that into "nothing happened".
        try { VrrStore.Save(run); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Error("The G-SYNC change record couldn't be completed", ex); }
        Log.Info($"G-SYNC run {run.Id} '{run.Title}' on {run.GpuName}: {run.Applied}/{run.Entries.Count} applied, restart {run.Restart}");
        return run;
    }

    /// <summary>All or nothing: when one value can't be written, or doesn't read back, the ones before it are put back.</summary>
    private static bool Write(IVrrSystem sys, VrrRun run, List<(RegistrySnapshot Was, RegistrySnapshot Target)> work)
    {
        for (var i = 0; i < work.Count; i++)
        {
            var (_, target) = work[i];
            var entry = run.Entries[i];
            try
            {
                // Writing creates a missing key; this must only ever change the one that is there.
                if (!sys.KeyExists(target.Path)) throw new IOException("The card's driver key is gone.");
                Put(sys, target);
                var now = sys.Read(target.Path, target.Name);
                if (!SameData(now, target)) throw new IOException($"It reads {VrrPlan.Raw(VrrStored.From(now).Value)} after writing {VrrPlan.Raw(entry.To)}.");
                entry.Status = VrrEntryStatus.Applied;
            }
            catch (Exception ex)
            {
                Log.Error($"G-SYNC: writing {target.Name}", ex);
                Undo(sys, run, work.Take(i + 1).ToList());
                entry.Status = VrrEntryStatus.Failed;
                entry.Message = TweakEngine.Friendly(ex) + (entry.Message == null ? "" : " " + entry.Message);
                foreach (var later in run.Entries.Skip(i + 1)) { later.Status = VrrEntryStatus.Failed; later.Message = "Not tried, because another value failed."; }
                return false;
            }
        }
        return true;
    }

    private static void Put(IVrrSystem sys, RegistrySnapshot target)
    {
        if (!target.Existed) sys.Delete(target.Path, target.Name);
        else if (target.Kind == "dword") sys.WriteNumber(target.Path, target.Name, VrrStored.From(target).Value!.Value);
        else sys.Restore(target);
    }

    private static bool Undo(IVrrSystem sys, VrrRun run, List<(RegistrySnapshot Was, RegistrySnapshot Target)> work)
    {
        var all = true;
        for (var i = work.Count - 1; i >= 0; i--)
            try
            {
                if (SameData(sys.Read(work[i].Was.Path, work[i].Was.Name), work[i].Was)) { run.Entries[i].Status = VrrEntryStatus.RolledBack; continue; }
                if (!sys.KeyExists(work[i].Was.Path)) throw new IOException("The card's driver key is gone.");
                Put(sys, work[i].Was);
                run.Entries[i].Status = VrrEntryStatus.RolledBack;
                run.Entries[i].Message = "Put back to what it was.";
            }
            catch (Exception ex)
            {
                all = false;
                Log.Error($"G-SYNC: putting back {work[i].Was.Name}", ex);
                run.Entries[i].Message = "The previous value couldn't be put back: " + TweakEngine.Friendly(ex);
            }
        return all;
    }

    private static async Task<(VrrRestartState, string)> RestartAsync(IVrrSystem sys, string instanceId)
    {
        AdapterRestart result;
        try { result = await sys.RestartAdapterAsync(instanceId, CancellationToken.None); }
        catch (Exception ex) { result = new(false, ex.Message); }
        if (!result.Ok) return (VrrRestartState.Failed, result.Message);
        for (var waited = TimeSpan.Zero; waited < StartLimit; waited += StartPoll)
        {
            if (sys.IsRunning(instanceId)) return result.RebootNeeded ? (VrrRestartState.RebootNeeded, "Windows needs a restart to finish.") : (VrrRestartState.Done, "The display driver was restarted and is running.");
            await sys.Delay(StartPoll, CancellationToken.None);
        }
        return (VrrRestartState.Failed, $"The card didn't start again within {StartLimit.TotalSeconds:0} seconds.");
    }

    /// <summary>A run as the lines of the app's results window.</summary>
    public static IEnumerable<TweakResult> Results(VrrRun run)
    {
        foreach (var e in run.Entries)
            yield return new(e.Name, VrrCatalog.TitleOf(e.Name), e.Status == VrrEntryStatus.Applied,
                e.Status == VrrEntryStatus.Applied ? $"{VrrCatalog.Describe(e.Name, e.From)} → {VrrCatalog.Describe(e.Name, e.To)}"
                : e.Status == VrrEntryStatus.RolledBack ? "Put back to what it was." : e.Message ?? "Failed.");
        if (run.Restart != VrrRestartState.NotAsked || run.RestartMessage != null)
            yield return new("restart", "Display driver restart", run.Restart is VrrRestartState.Done or VrrRestartState.RebootNeeded, run.RestartMessage ?? "");
    }
}
