using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Playbooks;

/// <summary>What the PC shows for one playbook action. Only <see cref="Applied"/> and
/// <see cref="RestartRequired"/> mean the change was read back and found in place.</summary>
public enum ItemStatus { Applied, RestartRequired, NotApplied, NeedsAttention, Unsupported, Unknown }

public sealed record PlaybookItemStatus(
    int Index, string Key, string Summary, string Type, string File,
    ItemStatus Status, string Detail, bool Reversible);

public sealed class PlaybookStatusReport
{
    public string PlaybookId { get; init; } = "";
    public string Title { get; init; } = "";
    public string Version { get; init; } = "";
    public DateTime Checked { get; init; }
    /// <summary>The run whose results were used, if the active version has been applied by Amethyst.</summary>
    public PlaybookRun? Run { get; init; }
    /// <summary>False when scheduled tasks were skipped (quick check): those actions are Unknown.</summary>
    public bool Complete { get; init; }
    public List<PlaybookItemStatus> Items { get; init; } = [];

    public int Count(ItemStatus s) => Items.Count(i => i.Status == s);
    /// <summary>Actions that can apply to this PC with the chosen options.</summary>
    public int Applicable => Items.Count(i => i.Status != ItemStatus.Unsupported && !i.Detail.StartsWith(NotSelected, StringComparison.Ordinal) && !i.Detail.StartsWith(TurnedOff, StringComparison.Ordinal));
    /// <summary>Verified in place, including those still waiting for a restart.</summary>
    public int InPlace => Count(ItemStatus.Applied) + Count(ItemStatus.RestartRequired);

    internal const string NotSelected = "Option not selected";
    internal const string TurnedOff = "Turned off";
}

public sealed partial class PlaybookExecutor
{
    /// <summary>When Windows last started. Changes made after it may still need a restart.</summary>
    public static DateTime LastBoot => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);

    /// <summary>
    /// The state of every action in the playbook's active version, read off the PC now. Read-only.
    /// <para>Uses the latest run of that version that wasn't rolled back to know what Amethyst did. Without one, it still
    /// reads what each registry, service and task action would set, so a playbook applied with another tool shows as
    /// applied too. Commands, file and app removals leave nothing to read back: they are Unknown unless they failed.</para>
    /// <para><paramref name="includeTasks"/>: reading a scheduled task starts schtasks.exe; a quick check (false) leaves
    /// task actions Unknown.</para>
    /// </summary>
    public async Task<PlaybookStatusReport> StatusAsync(PlaybookEntry entry, bool includeTasks = true, CancellationToken ct = default)
    {
        var parsed = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion);
        var selected = new HashSet<string>(entry.SelectedOptions, StringComparer.OrdinalIgnoreCase);
        var disabled = new HashSet<string>(entry.DisabledActions, StringComparer.OrdinalIgnoreCase);
        var build = WindowsVersion.Build;
        var run = Runs(entry.Id).FirstOrDefault(r => !r.RolledBack && r.Version == entry.ActiveVersion);
        var ran = run?.Actions.GroupBy(a => a.Key).ToDictionary(g => g.Key, g => g.First()) ?? [];
        var afterBoot = run != null && run.Finished > LastBoot;

        var items = new List<PlaybookItemStatus>();
        foreach (var a in parsed.Actions)
        {
            ct.ThrowIfCancellationRequested();
            var (status, detail) = await StatusOf(a);
            items.Add(new PlaybookItemStatus(a.Index, a.Key, a.Summary, a.Type, a.SourceFile, status, detail, !Irreversible.Contains(a.Type)));
        }
        return new PlaybookStatusReport
        {
            PlaybookId = entry.Id, Title = entry.Title, Version = entry.ActiveVersion, Checked = DateTime.Now,
            Run = run, Complete = includeTasks, Items = items,
        };

        async Task<(ItemStatus, string)> StatusOf(PlaybookAction a)
        {
            if (a.Builds.Count > 0 && !PlaybookParser.BuildMatches(a.Builds, build))
                return (ItemStatus.Unsupported, $"Not for Windows build {build}");
            if (!PlaybookParser.Applies(a, selected, build, out var reason))
                return (ItemStatus.NotApplied, PlaybookStatusReport.NotSelected + (string.IsNullOrEmpty(reason) ? "" : $" ({reason})"));
            if (!Supported.Contains(a.Type)) return (ItemStatus.Unsupported, $"Amethyst can't run '{a.Type}' actions");

            List<StateCheck> checks;
            if (ran.TryGetValue(a.Key, out var r))
            {
                switch (r.Outcome)
                {
                    case ActionOutcome.Failed: return (ItemStatus.NeedsAttention, Nonempty(r.Message, "Failed when applied"));
                    case ActionOutcome.Unsupported: return (ItemStatus.Unsupported, Nonempty(r.Message, "Not supported"));
                    case ActionOutcome.Skipped when r.SkippedOnThisPc: return (ItemStatus.Unsupported, Nonempty(r.Message, "Not on this PC"));
                }
                if (r.Outcome != ActionOutcome.Applied)
                    return disabled.Contains(a.Key) ? (ItemStatus.NotApplied, PlaybookStatusReport.TurnedOff) : (ItemStatus.NotApplied, Nonempty(r.Message, "Not applied in the last run"));
                checks = r.Checks ?? ExpectedState(a, r.Message);
                if (checks.Count == 0) return (ItemStatus.Unknown, $"Ran {run!.Finished:g}. A command or removal leaves nothing to read back");
            }
            else
            {
                if (disabled.Contains(a.Key)) return (ItemStatus.NotApplied, PlaybookStatusReport.TurnedOff);
                checks = ExpectedState(a, "");
                if (checks.Count == 0)
                    return (ItemStatus.Unknown, run == null ? "Not run by Amethyst. A command or removal can't be detected" : "Not in the last run. A command or removal can't be detected");
            }

            if (!includeTasks && checks.Any(c => c.Kind.StartsWith("task", StringComparison.Ordinal)))
                return (ItemStatus.Unknown, "Scheduled task: use Check status to read it");
            try
            {
                var off = new List<string>();
                foreach (var c in checks)
                    if (await Describe(c, ct) is { } problem) off.Add(problem);
                if (off.Count > 0) return (ItemStatus.NotApplied, (r != null ? "Changed back: " : "") + string.Join("; ", off));
                if (r != null && afterBoot) return (ItemStatus.RestartRequired, $"In place since {run!.Finished:g}. Restart to finish");
                return (ItemStatus.Applied, r != null ? "In place" : "Already set on this PC");
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (ItemStatus.Unknown, "Couldn't read it: " + TweakEngine.Friendly(ex));
            }
        }
    }

    private static string Nonempty(string? s, string fallback) => string.IsNullOrWhiteSpace(s) ? fallback : s;
}
