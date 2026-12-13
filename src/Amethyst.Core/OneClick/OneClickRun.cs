using System.Text;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.OneClick;

public enum StepOutcome { Pending, Running, Completed, Partial, Failed, Skipped, Cancelled }

public sealed class OneClickItemResult
{
    public string Name { get; set; } = "";
    public bool Success { get; set; }
    public string Message { get; set; } = "";
}

public sealed class OneClickStepRecord
{
    public string Id { get; set; } = "";
    public OneClickStepKind Kind { get; set; }
    public string Title { get; set; } = "";
    public StepOutcome Outcome { get; set; } = StepOutcome.Pending;
    public string Message { get; set; } = "";
    public List<OneClickItemResult> Items { get; set; } = [];
    /// <summary>The run id the step's own feature keeps (playbook run, GPU debloat run), for rollback on that page.</summary>
    public string? Data { get; set; }
    public string ManualPage { get; set; } = "";
    public List<string> TargetIds { get; set; } = [];
    public DateTime? Started { get; set; }
    public DateTime? Finished { get; set; }
}

/// <summary>One One-Click Optimization run: what was chosen, what each step did, and what verification found.</summary>
public sealed class OneClickRun
{
    public string RunId { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime? Finished { get; set; }
    public string Computer { get; set; } = Environment.MachineName;
    public string Windows { get; set; } = "";
    public List<OneClickStepRecord> Steps { get; set; } = [];
    public bool Cancelled { get; set; }
    public string? RestorePoint { get; set; }
    public string? Error { get; set; }
    /// <summary>What still needs the user: a restart, items to review.</summary>
    public List<string> FollowUps { get; set; } = [];

    public int Count(StepOutcome o) => Steps.Count(s => s.Outcome == o);

    public OperationOutcome Overall =>
        Error != null || Steps.Any(s => s.Outcome == StepOutcome.Failed) ? (Steps.Any(s => s.Outcome is StepOutcome.Completed or StepOutcome.Partial) ? OperationOutcome.Partial : OperationOutcome.Failed)
        : Steps.Any(s => s.Outcome == StepOutcome.Partial) ? OperationOutcome.Partial
        : Cancelled ? OperationOutcome.Cancelled
        : OperationOutcome.Success;

    public string Summary
    {
        get
        {
            var parts = new List<string>();
            void Add(StepOutcome o, string label) { var n = Count(o); if (n > 0) parts.Add($"{n} {label}"); }
            Add(StepOutcome.Completed, "completed");
            Add(StepOutcome.Partial, "partly completed");
            Add(StepOutcome.Failed, "failed");
            Add(StepOutcome.Skipped, "skipped");
            Add(StepOutcome.Cancelled, "not run (cancelled)");
            return parts.Count == 0 ? "Nothing ran" : string.Join(", ", parts);
        }
    }
}

/// <summary>Saved runs, newest first. Kept in the data folder beside the other features' own run records.</summary>
public static class OneClickHistory
{
    public static string Folder => AppPaths.Sub("oneclick", "runs");

    public static void Save(OneClickRun run) => Json.Save(Path.Combine(Folder, run.RunId + ".json"), run);

    public static List<OneClickRun> Runs() =>
        Directory.EnumerateFiles(Folder, "*.json").Select(Json.Load<OneClickRun>).Where(r => r != null).Cast<OneClickRun>()
            .OrderByDescending(r => r.Started).ToList();

    public static OneClickRun? Load(string runId) => Json.Load<OneClickRun>(Path.Combine(Folder, Path.GetFileName(runId) + ".json"));

    /// <summary>A plain-text report of a run, for saving or sharing.</summary>
    public static string Report(OneClickRun run)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Amethyst Toolkit: One-Click Optimization report");
        sb.AppendLine($"Version {AppInfo.Version}  ·  {run.Computer}  ·  {run.Windows}");
        sb.AppendLine($"Started {run.Started:g}{(run.Finished is { } f ? $", finished {f:g}" : "")}");
        sb.AppendLine($"Result: {run.Overall}. {run.Summary}.");
        if (run.RestorePoint != null) sb.AppendLine("Restore point: " + run.RestorePoint);
        if (run.Error != null) sb.AppendLine("Error: " + run.Error);
        foreach (var s in run.Steps)
        {
            sb.AppendLine();
            sb.AppendLine($"[{s.Outcome}] {s.Title}");
            if (s.Message.Length > 0) sb.AppendLine("  " + s.Message);
            foreach (var i in s.Items.OrderBy(i => i.Success))
                sb.AppendLine($"  {(i.Success ? "ok    " : "FAILED")} {i.Name}{(i.Message.Length > 0 ? ": " + i.Message : "")}");
        }
        if (run.FollowUps.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Still to do:");
            foreach (var follow in run.FollowUps) sb.AppendLine("  - " + follow);
        }
        return sb.ToString();
    }
}

/// <summary>
/// Runs a plan's chosen steps. Steps that need administrator rights run as one <see cref="SequenceJob"/> (one
/// prompt, one restore point), the rest as another in this process; both through the ordinary job runner. Between
/// steps a cancel request stops the rest. Verification reads everything back afterwards.
/// </summary>
public sealed class OneClickRunner
{
    /// <summary>Runs a sequence; returns null when the user cancelled before anything ran (declined the prompt).</summary>
    public delegate Task<JobResult?> RunSequence(SequenceJob job, bool needsAdmin, bool wantsRestorePoint, IProgress<JobProgress> progress);

    private readonly RunSequence _run;
    private readonly Func<OneClickStepRecord, CancellationToken, Task<(StepOutcome Outcome, string Message, List<OneClickItemResult> Items)>> _verify;

    public OneClickRunner(RunSequence run, Func<OneClickStepRecord, CancellationToken, Task<(StepOutcome, string, List<OneClickItemResult>)>>? verify = null)
    {
        _run = run;
        _verify = verify ?? DefaultVerifyAsync;
    }

    /// <summary>Fires whenever a step's record changes (on the caller's context if it has one).</summary>
    public event Action<OneClickStepRecord>? StepChanged;

    public static string CancelFileFor(string runId) => Path.Combine(AppPaths.Jobs, $"oneclick-{runId}.cancel");

    /// <summary>Asks the running sequence to stop after the step it's on.</summary>
    public static void RequestCancel(string runId)
    {
        try { File.WriteAllText(CancelFileFor(runId), "cancel"); } catch (Exception ex) { Log.Warn("One-Click cancel: " + ex.Message); }
    }

    /// <summary>Convenience: <see cref="Prepare"/> then <see cref="ExecuteAsync(OneClickRun, OneClickPlan, IReadOnlySet{string}, CancellationToken)"/>.</summary>
    public Task<OneClickRun> ExecuteAsync(OneClickPlan plan, IReadOnlySet<string> chosen, CancellationToken ct = default) =>
        ExecuteAsync(Prepare(plan, chosen), plan, chosen, ct);

    /// <summary>The run record before anything runs: every step listed, with what won't run already marked skipped.</summary>
    public static OneClickRun Prepare(OneClickPlan plan, IReadOnlySet<string> chosen)
    {
        var run = new OneClickRun
        {
            RunId = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            Started = DateTime.Now,
            Windows = $"{WindowsVersion.DisplayVersion} build {WindowsVersion.Build}",
        };
        foreach (var s in plan.Steps)
        {
            var record = new OneClickStepRecord { Id = s.Id, Kind = s.Kind, Title = s.Title, ManualPage = s.ManualPage, TargetIds = s.TargetIds.ToList() };
            if (s.State == PlanState.AlreadyDone) { record.Outcome = StepOutcome.Skipped; record.Message = "Already in place: " + s.Reason; }
            else if (s.State == PlanState.Unavailable) { record.Outcome = StepOutcome.Skipped; record.Message = "Not available: " + s.Reason; }
            else if (!chosen.Contains(s.Id)) { record.Outcome = StepOutcome.Skipped; record.Message = "Not selected."; }
            run.Steps.Add(record);
        }
        return run;
    }

    /// <summary>
    /// Runs the chosen steps of <paramref name="plan"/>, updating <paramref name="run"/> (from <see cref="Prepare"/>) as
    /// it goes. <paramref name="ct"/> only stops between steps; use <see cref="RequestCancel"/> for a running sequence.
    /// </summary>
    public async Task<OneClickRun> ExecuteAsync(OneClickRun run, OneClickPlan plan, IReadOnlySet<string> chosen, CancellationToken ct = default)
    {
        var steps = plan.Steps.Where(s => s.Kind == OneClickStepKind.Verify || s.State == PlanState.Ready).ToList();
        var cancelFile = CancelFileFor(run.RunId);
        try
        {
            var toRun = steps.Where(s => s.Job != null && chosen.Contains(s.Id)).ToList();
            var admin = toRun.Where(s => s.NeedsAdmin).ToList();
            var local = toRun.Where(s => !s.NeedsAdmin).ToList();
            var first = true;
            foreach (var (batch, needsAdmin) in new[] { (admin, true), (local, false) })
            {
                if (batch.Count == 0) continue;
                if (ct.IsCancellationRequested || File.Exists(cancelFile)) { MarkCancelled(run, batch); continue; }
                var wantsRestorePoint = first && toRun.Any(s => s.NeedsAdmin || !s.Reversible);
                first = false;
                var sequence = new SequenceJob
                {
                    Title = "One-Click Optimization", CancelFile = cancelFile,
                    Steps = batch.Select(s => new SequenceStep { Id = s.Id, Job = s.Job! }).ToList(),
                };
                foreach (var s in batch) Record(run, s.Id).Message = "Waiting…";
                var progress = new SequenceProgress(this, run, batch);
                var result = await _run(sequence, needsAdmin, wantsRestorePoint, progress);
                if (result == null)
                {
                    // Declined the permission prompt or the restore point question: nothing in this batch ran.
                    run.Cancelled = true;
                    MarkCancelled(run, batch, "Cancelled before it started. Nothing was changed.");
                    continue;
                }
                if (result.RestorePointMessage != null) run.RestorePoint = result.RestorePointMessage;
                if (result.Error != null && result.Steps == null)
                {
                    foreach (var s in batch) Set(run, s.Id, StepOutcome.Failed, result.Error, []);
                    continue;
                }
                foreach (var s in batch)
                {
                    var r = result.Steps?.FirstOrDefault(x => x.Id == s.Id);
                    if (r == null || !r.Ran) { run.Cancelled = true; Set(run, s.Id, StepOutcome.Cancelled, "Not run: cancelled before this step started.", []); continue; }
                    var items = r.Result.Results.Select(x => new OneClickItemResult { Name = x.Name, Success = x.Success, Message = x.Message }).ToList();
                    var outcome = r.Result.Error != null ? StepOutcome.Failed
                        : items.Count == 0 || items.All(i => i.Success) ? StepOutcome.Completed
                        : items.Any(i => i.Success) ? StepOutcome.Partial : StepOutcome.Failed;
                    var message = r.Result.Error ?? StepMessage(items);
                    var record = Set(run, s.Id, outcome, message, items);
                    record.Data = r.Result.Data;
                }
            }

            var verify = steps.FirstOrDefault(s => s.Kind == OneClickStepKind.Verify);
            if (verify != null && chosen.Contains(verify.Id))
            {
                var record = Record(run, verify.Id);
                record.Started = DateTime.Now;
                record.Outcome = StepOutcome.Running;
                StepChanged?.Invoke(record);
                var lines = new List<OneClickItemResult>();
                var bad = 0;
                foreach (var s in run.Steps.Where(s => s.Outcome is StepOutcome.Completed or StepOutcome.Partial or StepOutcome.Failed && s.Kind != OneClickStepKind.Cleanup))
                {
                    try
                    {
                        var (o, m, items) = await _verify(s, ct);
                        lines.Add(new OneClickItemResult { Name = s.Title, Success = o == StepOutcome.Completed, Message = m });
                        if (o != StepOutcome.Completed) bad++;
                        if (items.Count > 0) run.FollowUps.AddRange(items.Where(i => !i.Success).Select(i => $"{s.Title}: {i.Name} {i.Message}".Trim()));
                    }
                    catch (Exception ex)
                    {
                        Log.Error("One-Click verify " + s.Id, ex);
                        lines.Add(new OneClickItemResult { Name = s.Title, Success = false, Message = "Couldn't be checked: " + ex.Message });
                        bad++;
                    }
                }
                Set(run, verify.Id, lines.Count == 0 ? StepOutcome.Skipped : bad == 0 ? StepOutcome.Completed : StepOutcome.Partial,
                    lines.Count == 0 ? "Nothing changed, so there was nothing to check." : bad == 0 ? "Everything that ran is in place." : $"{bad} step(s) aren't fully in place. See below.", lines);
            }
        }
        catch (Exception ex)
        {
            Log.Error("One-Click Optimization failed", ex);
            run.Error = TweakEngine.Friendly(ex);
            foreach (var r in run.Steps.Where(r => r.Outcome is StepOutcome.Pending or StepOutcome.Running)) r.Outcome = StepOutcome.Failed;
        }
        finally
        {
            try { if (File.Exists(cancelFile)) File.Delete(cancelFile); } catch { /* best effort */ }
        }

        foreach (var r in run.Steps.Where(r => r.Outcome == StepOutcome.Pending)) { r.Outcome = StepOutcome.Cancelled; r.Message = "Not run."; }
        var ran = plan.Steps.Where(p => run.Steps.Any(r => r.Id == p.Id && r.Outcome is StepOutcome.Completed or StepOutcome.Partial)).ToList();
        if (RestartNote(ran.Select(p => p.Restart)) is { } note) run.FollowUps.Insert(0, note);
        run.Finished = DateTime.Now;
        try { OneClickHistory.Save(run); } catch (Exception ex) { Log.Error("Saving the One-Click run", ex); }
        OperationHistory.Add("One-Click Optimization", "One-Click Optimization", run.Overall, run.Summary);
        foreach (var s in run.Steps.Where(s => s.Outcome is StepOutcome.Completed or StepOutcome.Partial or StepOutcome.Failed && s.Kind != OneClickStepKind.Verify))
            OperationHistory.Add("One-Click Optimization", s.Title, s.Outcome switch { StepOutcome.Completed => OperationOutcome.Success, StepOutcome.Partial => OperationOutcome.Partial, _ => OperationOutcome.Failed },
                s.Outcome == StepOutcome.Completed ? null : s.Message);
        return run;
    }

    /// <summary>The most disruptive restart a set of changes needs, as an instruction; null when none is needed.</summary>
    public static string? RestartNote(IEnumerable<RestartRequirement> needs)
    {
        var r = needs.ToHashSet();
        return r.Contains(RestartRequirement.Reboot) ? "Restart Windows for every change to take effect."
            : r.Contains(RestartRequirement.SignOut) ? "Sign out and back in for every change to take effect."
            : r.Contains(RestartRequirement.Explorer) ? "Restart Explorer (or sign out) to see every change."
            : r.Contains(RestartRequirement.App) ? "Restart the affected apps for their changes to take effect."
            : null;
    }

    private static string StepMessage(List<OneClickItemResult> items)
    {
        if (items.Count == 0) return "Done.";
        var failed = items.Count(i => !i.Success);
        if (items.Count == 1) return items[0].Success ? (items[0].Message.Length > 0 ? items[0].Message : "Done.") : items[0].Message;
        return failed == 0 ? $"All {items.Count} changes completed." : $"{items.Count - failed} of {items.Count} completed, {failed} failed.";
    }

    private static OneClickStepRecord Record(OneClickRun run, string id) => run.Steps.First(s => s.Id == id);

    private OneClickStepRecord Set(OneClickRun run, string id, StepOutcome outcome, string message, List<OneClickItemResult> items)
    {
        var r = Record(run, id);
        r.Outcome = outcome;
        r.Message = message;
        r.Items = items;
        r.Started ??= DateTime.Now;
        r.Finished = DateTime.Now;
        StepChanged?.Invoke(r);
        return r;
    }

    private void MarkCancelled(OneClickRun run, IEnumerable<OneClickStep> steps, string message = "Not run: cancelled before this step started.")
    {
        run.Cancelled = true;
        foreach (var s in steps) Set(run, s.Id, StepOutcome.Cancelled, message, []);
    }

    /// <summary>Turns the sequence's progress (Done / StepScale = running step) into step records.</summary>
    private sealed class SequenceProgress(OneClickRunner owner, OneClickRun run, List<OneClickStep> batch) : IProgress<JobProgress>
    {
        private int _current = -1;

        public void Report(JobProgress p)
        {
            if (p.Total <= 0) return;
            var index = Math.Min(p.Done / JobRunner.StepScale, batch.Count);
            for (var i = Math.Max(_current, 0); i < index && i < batch.Count; i++)
            {
                var done = Record(run, batch[i].Id);
                if (done.Outcome == StepOutcome.Running) { done.Message = "Finishing…"; owner.StepChanged?.Invoke(done); }
            }
            if (index < batch.Count)
            {
                var r = Record(run, batch[index].Id);
                if (index != _current) { r.Outcome = StepOutcome.Running; r.Started = DateTime.Now; }
                r.Message = p.Step ?? r.Title;
                owner.StepChanged?.Invoke(r);
            }
            _current = index;
            owner.Progress = p.Fraction;
        }
    }

    /// <summary>Overall progress of the batch that's running, 0 to 1.</summary>
    public double Progress { get; private set; }

    // ---------- Verification ----------

    /// <summary>
    /// Reads back what a step changed, with the same checks the manual pages use: tweak state from the registry,
    /// the playbook's state check, and a fresh scan of the GPU software.
    /// </summary>
    public static async Task<(StepOutcome, string, List<OneClickItemResult>)> DefaultVerifyAsync(OneClickStepRecord step, CancellationToken ct)
    {
        switch (step.Kind)
        {
            case OneClickStepKind.Tweaks:
            {
                var engine = new TweakEngine();
                var items = new List<OneClickItemResult>();
                foreach (var id in step.TargetIds)
                {
                    var t = DefinitionCatalog.Default.Find(id);
                    if (t == null) continue;
                    var s = engine.Evaluate(t);
                    items.Add(new OneClickItemResult { Name = t.Name, Success = s.Status == TweakStatus.Applied, Message = s.Status == TweakStatus.Applied ? "" : $"is {s.Status}{(s.Reason == null ? "" : ": " + s.Reason)}" });
                }
                var ok = items.Count(i => i.Success);
                return (ok == items.Count ? StepOutcome.Completed : StepOutcome.Partial, $"{ok} of {items.Count} tweaks read back as applied.", items);
            }
            case OneClickStepKind.Playbook:
            {
                var entry = step.TargetIds.Count > 0 ? PlaybookLibrary.Get(step.TargetIds[0]) : null;
                if (entry == null) return (StepOutcome.Partial, "The playbook is no longer in the library, so it couldn't be checked.", []);
                var report = await new PlaybookExecutor().StatusAsync(entry, includeTasks: true, ct);
                var applicable = report.Applicable;
                var inPlace = report.InPlace;
                var restart = report.Count(ItemStatus.RestartRequired);
                var message = $"{inPlace} of {applicable} checkable actions in place" + (restart > 0 ? $" ({restart} after a restart)" : "") + ".";
                return (inPlace >= applicable ? StepOutcome.Completed : StepOutcome.Partial, message, []);
            }
            case OneClickStepKind.GpuDebloat:
            {
                var scan = await GpuScanner.ScanAsync(ct: ct);
                var components = scan.Installations.SelectMany(i => i.Components).ToDictionary(c => c.Id, c => c);
                var items = step.TargetIds.Where(components.ContainsKey).Select(id => components[id])
                    .Select(c => new OneClickItemResult { Name = c.Name, Success = c.AlreadyDone, Message = c.AlreadyDone ? "" : "is still " + c.Status })
                    .ToList();
                var gone = step.TargetIds.Count(id => !components.ContainsKey(id)); // no longer found: removed, which counts as done
                var ok = items.Count(i => i.Success) + gone;
                return (ok == step.TargetIds.Count ? StepOutcome.Completed : StepOutcome.Partial, $"{ok} of {step.TargetIds.Count} components read back as turned off.", items);
            }
            default:
                return (StepOutcome.Completed, "", []);
        }
    }
}
