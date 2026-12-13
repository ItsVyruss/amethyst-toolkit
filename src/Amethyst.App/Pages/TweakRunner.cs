using Amethyst.Core;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// The one way tweaks are applied or reverted, from any page: confirm (listing risks and conflicts), offer a
/// restore point for risky changes, elevate only if needed, record history and show honest results. Several
/// tweaks share one administrator prompt and one restore point.
/// </summary>
public static class TweakRunner
{
    /// <summary>Returns false when the user cancelled before anything ran.</summary>
    public static async Task<bool> RunAsync(MainWindow main, string area, IReadOnlyList<Tweak> apply, IReadOnlyList<Tweak> undo, IEnumerable<string> appliedIds)
    {
        var count = apply.Count + undo.Count;
        if (count == 0) return false;

        var notes = new List<string>();
        foreach (var t in apply.Where(t => t.Risk != Risk.Safe)) notes.Add($"{t.Risk} risk: {t.Name}. {t.Impact}");
        var after = appliedIds.Except(undo.Select(t => t.Id)).Concat(apply.Select(t => t.Id)).ToHashSet();
        foreach (var t in apply)
            foreach (var c in t.Conflicts.Where(after.Contains))
                notes.Add($"Conflict: {t.Name} conflicts with {DefinitionCatalog.Default.Find(c)?.Name ?? c}.");
        var needsAdmin = apply.Concat(undo).Any(t => t.RequiresAdmin);
        var risky = apply.Any(t => t.Risk != Risk.Safe) || needsAdmin;
        var restart = Jobs.RestartNote(apply.Concat(undo));
        if (restart.Length > 0) notes.Add(restart);
        if (needsAdmin) notes.Add("Windows will ask for administrator permission.");
        if (risky && AppSettings.Current.CreateRestorePoints) notes.Add("You'll be asked whether to create a System Restore point first.");
        notes.Add("Original values are backed up so every change can be undone.");

        string title, message, confirm;
        if (count == 1)
        {
            var t = apply.Count == 1 ? apply[0] : undo[0];
            var applying = apply.Count == 1;
            title = applying ? $"Apply \"{t.Name}\"?" : $"Revert \"{t.Name}\"?";
            message = applying ? t.Description : "Restores the values that were in place before this tweak was applied.";
            confirm = applying ? "Apply" : "Revert";
        }
        else
        {
            title = $"Apply {count} changes?";
            message = string.Join("\n", apply.Select(t => "Apply: " + t.Name).Concat(undo.Select(t => "Revert: " + t.Name)));
            confirm = "Apply changes";
        }
        if (!Dialog.Confirm(main, title, message, confirm, apply.Any(t => t.Risk == Risk.Advanced) ? DialogKind.Warning : DialogKind.Question, notes)) return false;

        var job = new TweakJob
        {
            Title = count == 1 ? $"{(apply.Count == 1 ? apply[0] : undo[0]).Category?.Title}: {(apply.Count == 1 ? "" : "revert ")}{(apply.Count == 1 ? apply[0] : undo[0]).Name}" : $"{area}: {count} change(s)",
            Apply = apply.Select(t => t.Id).ToList(), Undo = undo.Select(t => t.Id).ToList(),
        };
        var result = await Jobs.RunAsync(main, job, needsAdmin, risky);
        if (result == null) return true;
        var outcome = result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed;
        OperationHistory.Add(area, job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
        Jobs.ShowResults(main, job.Title, result, restart.Length == 0 ? null : restart);
        return true;
    }

    /// <summary>The counts the dashboard, the top bar and the Pending Changes badge share.</summary>
    public static (int Applied, int Total, int Todo, int Attention) Count(IEnumerable<(Tweak Tweak, TweakState State)> rows)
    {
        int applied = 0, total = 0, todo = 0, attention = 0;
        foreach (var (t, s) in rows)
        {
            if (t.Kind != TweakKind.Toggle || t.Retired) continue;
            if (s.Status != TweakStatus.Unavailable) total++;
            if (s.Status == TweakStatus.Applied) applied++;
            if (IsTodo(t, s)) todo++;
            if (s.Status is TweakStatus.Partial or TweakStatus.Error) attention++;
        }
        return (applied, total, todo, attention);
    }

    /// <summary>A recommended toggle that isn't fully in place: what "Pending Changes" lists.</summary>
    public static bool IsTodo(Tweak t, TweakState s) =>
        t.Kind == TweakKind.Toggle && t.Recommended == true && s.Status is TweakStatus.NotApplied or TweakStatus.Partial;
}
