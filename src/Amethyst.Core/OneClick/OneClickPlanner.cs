using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.OneClick;

public enum OneClickStepKind { Playbook, Tweaks, GpuDebloat, Cleanup, Verify }

/// <summary>Where a planned step stands before anything runs.</summary>
public enum PlanState
{
    /// <summary>Will run if left selected.</summary>
    Ready,
    /// <summary>Already in place on this PC (applied by hand or by an earlier run): nothing to do.</summary>
    AlreadyDone,
    /// <summary>Can't run here (no playbook imported, no supported GPU software, another operation running…).</summary>
    Unavailable,
}

/// <summary>
/// One operation One-Click Optimization can run. Every step is an ordinary job (the same tweak engine, playbook
/// executor, GPU debloater and maintenance actions the manual pages use), so validation, backups, verification,
/// history and rollback are shared with manual use.
/// </summary>
public sealed class OneClickStep
{
    public string Id { get; init; } = "";
    public OneClickStepKind Kind { get; init; }
    public string Title { get; init; } = "";
    /// <summary>What it does, in one or two sentences.</summary>
    public string Detail { get; init; } = "";
    /// <summary>Individual items the step covers (tweak names, components…), for the preview.</summary>
    public List<string> Items { get; init; } = [];
    /// <summary>Warnings the user should read before running (irreversible actions, risk levels).</summary>
    public List<string> Warnings { get; init; } = [];
    public PlanState State { get; init; }
    /// <summary>Why it's already done or unavailable.</summary>
    public string? Reason { get; init; }
    /// <summary>Selected by default: the step is Ready and safe to include without the user choosing it.</summary>
    public bool DefaultOn { get; init; }
    public bool NeedsAdmin { get; init; }
    /// <summary>Everything the step changes can be undone from Amethyst (backups or rollback).</summary>
    public bool Reversible { get; init; }
    public RestartRequirement Restart { get; init; }
    /// <summary>Sidebar key of the page where this can be done or undone by hand.</summary>
    public string ManualPage { get; init; } = "";
    /// <summary>The job that runs it; null for verification, which the app does itself after the jobs.</summary>
    public OperationJob? Job { get; init; }
    /// <summary>Ids the step acts on, for verification (tweak ids, GPU component ids, playbook id).</summary>
    public List<string> TargetIds { get; init; } = [];
    public GpuVendor? Vendor { get; init; }
}

/// <summary>Something One-Click Optimization deliberately leaves to its own page, with the reason shown to the user.</summary>
public sealed record OneClickHandOff(string Title, string Status, string Reason, string ManualPage, string? ItemId = null);

public sealed class OneClickPlan
{
    public DateTime Created { get; init; } = DateTime.Now;
    public List<OneClickStep> Steps { get; init; } = [];
    public List<OneClickHandOff> HandOffs { get; init; } = [];
    public IEnumerable<OneClickStep> Runnable => Steps.Where(s => s.State == PlanState.Ready && s.Kind != OneClickStepKind.Verify);
}

/// <summary>What was read from this PC: the planner's only inputs, so the plan is reproducible and testable.</summary>
public sealed class OneClickInputs
{
    public List<(Tweak Tweak, TweakState State)> Tweaks { get; init; } = [];
    public List<PlaybookEntry> Playbooks { get; init; } = [];
    public Func<string, List<PlaybookRun>> PlaybookRuns { get; init; } = _ => [];
    /// <summary>Actions that will run, per playbook id, for the active version and the user's options.</summary>
    public Func<PlaybookEntry, IReadOnlyList<PlaybookAction>?> PlaybookActions { get; init; } = _ => null;
    public GpuScanResult? Gpu { get; init; }
    public bool GpuBusy { get; init; }
    public List<Tweak> Cleanup { get; init; } = [];
    public BiosHardware? Hardware { get; init; }
    public ScewinTool? Scewin { get; init; }
    public NvramScript? BiosRead { get; init; }
    public List<BiosPreset> BiosPresets { get; init; } = [];
}

/// <summary>
/// Turns what was read from the PC into the list of operations One-Click Optimization proposes. It never
/// proposes anything already in place, never a second copy of something an earlier run (or the user) did, and
/// never anything a manual page asks the user to review setting by setting (BIOS writes, driver installs).
/// </summary>
public static class OneClickPlanner
{
    /// <summary>Safe cleanup actions, by tweak id. The Recycle Bin and the component store are left to the user.</summary>
    public static readonly string[] CleanupIds = ["maintenance.user-temp", "maintenance.windows-temp"];

    public static OneClickPlan Build(OneClickInputs input)
    {
        var steps = new List<OneClickStep>();
        steps.Add(PlaybookStep(input));
        steps.Add(TweakStep(input));
        steps.AddRange(GpuSteps(input));
        steps.AddRange(CleanupSteps(input));
        steps.Add(new OneClickStep
        {
            Id = "verify", Kind = OneClickStepKind.Verify, Title = "Verify the results",
            Detail = "Reads every changed setting back from the PC and reports what is in place, what isn't and why.",
            State = PlanState.Ready, DefaultOn = true, Reversible = true, ManualPage = "history",
        });
        return new OneClickPlan { Steps = steps, HandOffs = HandOffs(input) };
    }

    // ---------- Playbook ----------

    private static OneClickStep PlaybookStep(OneClickInputs input)
    {
        OneClickStep Unavailable(string reason) => new()
        {
            Id = "playbook", Kind = OneClickStepKind.Playbook, Title = "Apply the debloat playbook",
            Detail = "Runs an imported AME playbook (.apbx) with the options you chose on the Playbooks page.",
            State = PlanState.Unavailable, Reason = reason, ManualPage = "playbooks", NeedsAdmin = true,
        };

        if (input.Playbooks.Count == 0) return Unavailable("No playbook is imported. Import an .apbx on the Playbooks page to include it.");
        var entry = input.Playbooks.FirstOrDefault(PlaybookSources.IsOfficial)
                    ?? (input.Playbooks.Count == 1 ? input.Playbooks[0] : null);
        if (entry == null)
            return Unavailable($"{input.Playbooks.Count} playbooks are imported and none is the Amethyst OS playbook. Apply the one you want on the Playbooks page; playbooks can conflict, so Amethyst won't choose for you.");

        var title = $"Apply {entry.Title} v{entry.ActiveVersion}";
        var applied = input.PlaybookRuns(entry.Id).FirstOrDefault(r => r.Version == entry.ActiveVersion && !r.RolledBack && r.Count(ActionOutcome.Applied) > 0);
        if (applied != null)
            return new OneClickStep
            {
                Id = "playbook", Kind = OneClickStepKind.Playbook, Title = title, State = PlanState.AlreadyDone, ManualPage = "playbooks",
                Detail = "Runs the imported playbook with the options you chose on the Playbooks page.",
                Reason = $"v{entry.ActiveVersion} was applied on {applied.Finished:g} and hasn't been rolled back. Reapply or check it on the Playbooks page.",
                TargetIds = [entry.Id], NeedsAdmin = true,
            };

        var actions = input.PlaybookActions(entry);
        if (actions == null) return Unavailable($"{entry.Title} v{entry.ActiveVersion} can't be read. Open it on the Playbooks page to see why.");
        var unsupported = actions.Count(a => !PlaybookExecutor.Supported.Contains(a.Type));
        var irreversible = actions.Count(a => PlaybookExecutor.Irreversible.Contains(a.Type));
        var warnings = new List<string>();
        if (irreversible > 0) warnings.Add($"{irreversible} of the playbook's actions run commands, delete files or remove apps. These can't be rolled back.");
        if (unsupported > 0) warnings.Add($"{unsupported} action(s) aren't supported by Amethyst and will be skipped and reported.");
        if (entry.Update != null) warnings.Add($"v{entry.Update.Version} is available. Download it on the Playbooks page first if you want the newer version.");
        return new OneClickStep
        {
            Id = "playbook", Kind = OneClickStepKind.Playbook, Title = title, State = PlanState.Ready, ManualPage = "playbooks",
            Detail = $"Runs {actions.Count} action(s) with the options chosen on the Playbooks page. Registry, service and task changes can be rolled back there.",
            Warnings = warnings, NeedsAdmin = true, Reversible = irreversible == 0, Restart = RestartRequirement.Reboot,
            // Applying a playbook was chosen when it was imported; it's still only run after the confirmation lists it.
            DefaultOn = true,
            TargetIds = [entry.Id],
            Job = new PlaybookApplyJob
            {
                Title = $"{entry.Title} v{entry.ActiveVersion}", PlaybookId = entry.Id, Version = entry.ActiveVersion,
                Options = entry.SelectedOptions.ToList(), DisabledActions = entry.DisabledActions.ToList(),
            },
        };
    }

    // ---------- Tweaks ----------

    private static OneClickStep TweakStep(OneClickInputs input)
    {
        var todo = input.Tweaks.Where(r => TweakSelection.IsTodo(r.Tweak, r.State)).Select(r => r.Tweak).ToList();
        var (applied, total, _, _) = TweakSelection.Count(input.Tweaks);
        const string detail = "Applies the recommended Windows and app tweaks that aren't in place yet. Each one is backed up and read back; undo any of them on its page.";
        if (todo.Count == 0)
            return new OneClickStep
            {
                Id = "tweaks", Kind = OneClickStepKind.Tweaks, Title = "Apply recommended tweaks", Detail = detail, ManualPage = "pending",
                State = PlanState.AlreadyDone, Reason = $"Every recommended tweak is already applied ({applied} of {total} tweaks in place).",
            };
        var warnings = todo.Where(t => t.Risk != Risk.Safe).Select(t => $"{t.Risk} risk: {t.Name}. {t.Impact}").ToList();
        // The most disruptive one decides (App is listed after Reboot in the enum but is the least of them).
        var needs = todo.Select(t => t.Restart).ToHashSet();
        var restart = new[] { RestartRequirement.Reboot, RestartRequirement.SignOut, RestartRequirement.Explorer, RestartRequirement.App }.FirstOrDefault(needs.Contains);
        return new OneClickStep
        {
            Id = "tweaks", Kind = OneClickStepKind.Tweaks, Title = $"Apply {todo.Count} recommended tweak{(todo.Count == 1 ? "" : "s")}",
            Detail = detail, ManualPage = "pending", State = PlanState.Ready, DefaultOn = true, Reversible = true,
            Items = todo.Select(t => $"{t.Category?.Title ?? "Tweaks"}: {t.Name}").ToList(), Warnings = warnings,
            NeedsAdmin = todo.Any(t => t.RequiresAdmin), Restart = restart,
            TargetIds = todo.Select(t => t.Id).ToList(),
            Job = new TweakJob { Title = $"One-Click: {todo.Count} recommended tweak(s)", Apply = todo.Select(t => t.Id).ToList() },
        };
    }

    // ---------- GPU software ----------

    private static IEnumerable<OneClickStep> GpuSteps(OneClickInputs input)
    {
        if (input.Gpu == null || input.Gpu.Installations.Count == 0)
        {
            yield return new OneClickStep
            {
                Id = "gpu", Kind = OneClickStepKind.GpuDebloat, Title = "Turn off GPU software telemetry", ManualPage = "gpudebloat",
                Detail = "Disables the NVIDIA or AMD background services, tasks and startup entries the Recommended preset covers.",
                State = PlanState.Unavailable, Reason = input.Gpu == null ? "The GPU software couldn't be scanned." : "No NVIDIA or AMD driver software was found.",
            };
            yield break;
        }
        foreach (var install in input.Gpu.Installations)
        {
            // Only the reversible part of the Recommended preset: uninstalls and file deletions stay on the GPU page,
            // where each is confirmed on its own.
            var chosen = install.Components.Where(c => c.Selectable && c.Preset == PresetLevel.Recommended && c.Reversible).ToList();
            var id = "gpu-" + install.Vendor.ToString().ToLowerInvariant();
            var title = $"Turn off {install.Title} telemetry and background extras";
            const string detail = "Disables the background services, scheduled tasks and startup entries in the GPU Driver Debloat page's Recommended preset. The driver, control panel and app stay. Every change can be restored there.";
            if (input.GpuBusy)
                yield return new OneClickStep { Id = id, Kind = OneClickStepKind.GpuDebloat, Title = title, Detail = detail, ManualPage = "gpudebloat", State = PlanState.Unavailable, Reason = "Another GPU operation is running.", Vendor = install.Vendor };
            else if (chosen.Count == 0)
                yield return new OneClickStep
                {
                    Id = id, Kind = OneClickStepKind.GpuDebloat, Title = title, Detail = detail, ManualPage = "gpudebloat", Vendor = install.Vendor,
                    State = PlanState.AlreadyDone, Reason = "Everything reversible in the Recommended preset is already turned off.",
                };
            else
                yield return new OneClickStep
                {
                    Id = id, Kind = OneClickStepKind.GpuDebloat, Title = title, Detail = detail, ManualPage = "gpudebloat", Vendor = install.Vendor,
                    State = PlanState.Ready, DefaultOn = true, Reversible = true, NeedsAdmin = true,
                    Restart = chosen.Any(c => c.Restart == RestartNeed.Restart) ? RestartRequirement.Reboot : RestartRequirement.None,
                    Items = chosen.Select(c => $"{c.Name}: {c.MethodText}").ToList(),
                    TargetIds = chosen.Select(c => c.Id).ToList(),
                    Job = new GpuDebloatJob { Title = $"GPU debloat ({install.Title}): {chosen.Count} component(s)", Vendor = install.Vendor, ComponentIds = chosen.Select(c => c.Id).ToList() },
                };
        }
    }

    // ---------- Cleanup ----------

    private static IEnumerable<OneClickStep> CleanupSteps(OneClickInputs input)
    {
        foreach (var t in input.Cleanup.Where(t => t.Kind == TweakKind.Action))
            yield return new OneClickStep
            {
                Id = "cleanup-" + t.Id, Kind = OneClickStepKind.Cleanup, Title = t.Name, Detail = t.Description, ManualPage = "optimization",
                State = PlanState.Ready, DefaultOn = true, NeedsAdmin = t.RequiresAdmin,
                Warnings = t.Risk == Risk.Safe ? [] : [t.Impact],
                TargetIds = [t.Id],
                Job = new ActionJob { Title = t.Name, TweakId = t.Id },
            };
    }

    // ---------- Left to their own pages ----------

    private static List<OneClickHandOff> HandOffs(OneClickInputs input)
    {
        var list = new List<OneClickHandOff>();
        var hw = input.Hardware;
        // BIOS: writing firmware settings is never automatic. Show what fits, and send the user to review it.
        string biosStatus, biosReason;
        string? presetId = null;
        if (hw != null && !hw.IsAmi)
        {
            biosStatus = "Not supported";
            biosReason = $"SCEWIN only works on AMI Aptio firmware; this PC's BIOS is from {(hw.BiosVendor.Length > 0 ? hw.BiosVendor : "an unknown vendor")}.";
        }
        else if (input.Scewin == null || input.Scewin.Problem != null)
        {
            biosStatus = "SCEWIN not set up";
            biosReason = (input.Scewin?.Problem ?? "SCEWIN_64.exe hasn't been added yet.") + " Set it up on the BIOS / SCEWIN page to see which presets fit.";
        }
        else
        {
            var fits = new List<(BiosPreset Preset, PresetCheck? Check)>();
            foreach (var p in input.BiosPresets.Where(p => p.Bundled))
            {
                if (hw != null && !p.Platform.Equals("Any", StringComparison.OrdinalIgnoreCase) && !p.Platform.Equals(hw.CpuVendor, StringComparison.OrdinalIgnoreCase)) continue;
                var check = input.BiosRead != null && hw != null ? Bios.BiosPresets.Check(p, input.BiosRead, hw) : null;
                if (check?.Fit == PresetFit.Incompatible) continue;
                fits.Add((p, check));
            }
            if (fits.Count == 0)
            {
                biosStatus = "No matching preset";
                biosReason = "None of the bundled presets fit this platform. Settings can still be changed one by one on the BIOS / SCEWIN page.";
            }
            else
            {
                var best = fits[0];
                presetId = best.Preset.Id;
                biosStatus = best.Check == null ? $"{best.Preset.Title}: read the BIOS to check" : $"{best.Preset.Title}: {best.Check.Summary}";
                biosReason = "BIOS settings are written only after you review each change on the BIOS / SCEWIN page, with a backup taken first. One-Click Optimization never writes firmware settings.";
            }
        }
        list.Add(new OneClickHandOff("BIOS preset (SCEWIN)", biosStatus, biosReason, "bios", presetId));

        var adapters = input.Gpu?.Adapters.Where(a => a.Supported).ToList() ?? [];
        list.Add(new OneClickHandOff("GPU driver install",
            adapters.Count == 0 ? "No NVIDIA or AMD GPU found" : string.Join(", ", adapters.Select(a => $"{a.Name} {a.DisplayVersion}")),
            "Installing a driver downloads several hundred MB, replaces the display driver and may need a restart, so it's started from the GPU Driver Debloat page, never automatically. One-Click never reinstalls a driver.",
            "gpudebloat"));
        list.Add(new OneClickHandOff("NVIDIA profiles (.nip)", "Per game", "Profiles are chosen per game, so they're applied from the NVIDIA Inspector page.", "nvidia"));
        return list;
    }
}
