using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Checkup;

/// <summary>
/// Puts chosen playbook entries in place, one by one. Every value is read and saved first, and the result is kept as a
/// playbook run, so it shows in History and is undone from there like any other.
/// </summary>
public static class PlaybookRepairs
{
    public sealed record Outcome(string? RunId, List<TweakResult> Results);

    public static Outcome Apply(PlaybookRepairJob job, RegistryAccess registry, CancellationToken ct, IProgress<JobProgress>? progress = null, ISystemReader? pc = null)
    {
        var entry = PlaybookLibrary.Get(job.PlaybookId) ?? throw new InvalidOperationException("Playbook not found.");
        progress?.Report(new(0, 0, "Reading the playbook and this PC again…"));
        var parsed = PlaybookLibrary.Load(job.PlaybookId, job.Version);
        pc ??= new WindowsReader(registry);
        // Worked out from the playbook and the PC here, never taken from the job.
        var checks = new PlaybookVerifier(pc).Verify(parsed, entry.Id, entry.Title, job.Version, job.Options.ToHashSet(StringComparer.OrdinalIgnoreCase), job.DisabledActions.ToHashSet(), ct: ct)
            .Selected.GroupBy(c => c.Item.Id).ToDictionary(g => g.Key, g => g.First());
        var run = new PlaybookRun
        {
            RunId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], PlaybookId = entry.Id, Title = entry.Title, Version = job.Version, Started = DateTime.Now, Options = job.Options, Repair = true,
        };
        var results = new List<TweakResult>();
        var file = Path.Combine(PlaybookLibrary.RunsDir(entry.Id), run.RunId + ".json");
        // Each original value goes in here before it is replaced, so not even a crash loses one.
        using var journal = PlaybookJournal.Begin(run);
        try
        {
            for (var i = 0; i < job.Items.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var id = job.Items[i];
                if (!checks.TryGetValue(id, out var c)) { results.Add(new(id, id, false, "Not an entry of this playbook with the chosen options.")); continue; }
                progress?.Report(new(i, job.Items.Count, c.Item.Title));
                if (c.Item.Status == CheckStatus.Applied) { results.Add(new(id, c.Item.Title, true, "Already in place.")); continue; }
                if (c.Repairs.Count == 0) { results.Add(new(id, c.Item.Title, false, "Amethyst can't set this on its own. " + c.Item.FixText)); continue; }
                var action = new ActionRunResult { Index = c.Action, Key = parsed.Actions[c.Action].Key, Type = "repair", Summary = c.Item.Title, Reversible = true, Checks = [] };
                run.Actions.Add(action);
                var undo = new List<RollbackItem>();
                try
                {
                    foreach (var r in c.Repairs) Make(r, registry, pc, new RollbackLog(undo, journal), action.Checks);
                    // Written is not the same as in place: read it back.
                    foreach (var r in c.Repairs) Confirm(r, registry);
                    action.Outcome = ActionOutcome.Applied;
                    action.Message = "Set and read back.";
                    run.Rollback.AddRange(undo);
                    results.Add(new(id, c.Item.Title, true, c.Item.Restart.Length > 0 ? $"In place. {c.Item.Restart} to finish." : "In place."));
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // Half an entry is worse than none: put back what this one already changed.
                    foreach (var u in Enumerable.Reverse(undo))
                        try { if (u.Kind == "task") SetTask(u.Path!, u.TaskEnabled == true); else foreach (var s in u.Values) registry.Restore(s); }
                        catch (Exception e2) { Log.Error("Undoing a failed repair", e2); run.Rollback.Add(u); }
                    action.Outcome = ActionOutcome.Failed;
                    action.Message = TweakEngine.Friendly(ex);
                    results.Add(new(id, c.Item.Title, false, action.Message));
                }
                journal.Add(action);
            }
        }
        finally
        {
            // Also when it was cancelled halfway: what is done can then still be undone.
            run.Finished = DateTime.Now;
            if (run.Actions.Count > 0) Json.Save(file, run);
            journal.Complete();
        }
        if (run.Actions.Count == 0) return new(null, results);
        var ok = results.Count(r => r.Success);
        OperationHistory.Add("PC Checker", $"Fixed {ok} of {results.Count} entries of {entry.Title}", ok == results.Count ? OperationOutcome.Success : ok > 0 ? OperationOutcome.Partial : OperationOutcome.Failed,
            string.Join("; ", results.Take(20).Select(r => r.Name + (r.Success ? "" : ": " + r.Message))));
        return new(run.RunId, results);
    }

    private static void Make(Repair r, RegistryAccess registry, ISystemReader pc, RollbackLog undo, List<StateCheck> checks)
    {
        // The verifier leaves these out already. Checked again here, because this is the only place that writes.
        if (r.Kind == "task" ? PlaybookVerifier.ProtectedTask(r.Path) : !PlaybookVerifier.Repairable(r.Path, r.Name)) throw new InvalidOperationException("This belongs to Windows' security or servicing, which Amethyst doesn't change.");
        switch (r.Kind)
        {
            case "task":
                var was = pc.TaskEnabled(r.Path) ?? throw new InvalidOperationException("The task isn't there any more.");
                undo.Add(new() { Kind = "task", Path = r.Path, TaskEnabled = was });
                SetTask(r.Path, r.Data == "enabled");
                checks.Add(new() { Kind = r.Data == "enabled" ? "taskEnabled" : "taskDisabled", Path = r.Path });
                break;
            case "delete":
                undo.Around(new() { Kind = "registry", Path = r.Path, Values = [registry.Read(r.Path, r.Name)] }, () => registry.Delete(r.Path, r.Name));
                checks.Add(new() { Kind = "valueAbsent", Path = r.Path, Name = r.Name });
                break;
            default:
                if (r.Kind == "service" && !registry.KeyExists(r.Path)) throw new InvalidOperationException("The service isn't there any more.");
                undo.Around(new() { Kind = "registry", Path = r.Path, Values = [registry.Capture(r.Path, r.Name)] }, () => registry.Write(r.Path, r.Name, r.ValueKind, r.Data));
                checks.Add(new() { Kind = "value", Path = r.Path, Name = r.Name, ValueKind = r.ValueKind, Data = r.Data });
                break;
        }
    }

    private static void Confirm(Repair r, RegistryAccess registry)
    {
        if (r.Kind == "task") return; // schtasks reports its own failures
        var now = registry.Read(r.Path, r.Name);
        if (r.Kind == "delete" ? now.Existed : !now.Existed || !RegistryAccess.SameData(r.ValueKind, now.Data, r.Data)) throw new InvalidOperationException("Windows didn't keep the new value.");
    }

    private static void SetTask(string path, bool enabled)
    {
        if (path.Contains('"')) throw new ArgumentException("Invalid task name.");
        var r = ProcessRunner.RunAsync("schtasks.exe", $"/Change /TN \"{path}\" {(enabled ? "/Enable" : "/Disable")}", TimeSpan.FromSeconds(30)).GetAwaiter().GetResult();
        if (!r.Ok) throw new InvalidOperationException(r.Combined);
    }
}
