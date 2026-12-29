using Amethyst.Core.Elevation;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Checkup;

public enum MasterUse { Included, Optional, Excluded }

/// <summary>One setting of the Master Profile, or one that was left out and why.</summary>
public sealed record MasterItem
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = "";
    public MasterUse Use { get; init; }
    public string Reason { get; init; } = "";
    /// <summary>The profiles it came from.</summary>
    public IReadOnlyList<string> From { get; init; } = [];
    public Tweak? Tweak { get; init; }
    public TweakState State { get; init; } = TweakState.NotApplied;
    public bool IsPowerPlan { get; init; }
    public bool Applied => State.Status == TweakStatus.Applied;
    public bool Available => State.Status is not (TweakStatus.Unavailable or TweakStatus.Error);
}

public sealed record MasterPlan(HardwareProfile Hardware, List<MasterItem> Items, List<string> Sources, int Duplicates, List<string> HardwareNotes, string? ActivePlan)
{
    public IEnumerable<MasterItem> In(MasterUse use) => Items.Where(i => i.Use == use);
    public IEnumerable<MasterItem> Missing => In(MasterUse.Included).Where(i => i.Available && !i.Applied);
    public int AppliedCount => In(MasterUse.Included).Count(i => i.Applied);
    public int IncludedCount => In(MasterUse.Included).Count(i => i.Available);
}

public sealed class MasterRun
{
    public string Id { get; set; } = "";
    public DateTime Applied { get; set; }
    public string AppVersion { get; set; } = "";
    public List<string> Tweaks { get; set; } = [];
    public Guid? PreviousPlan { get; set; }
    public Guid? NewPlan { get; set; }
    public DateTime? Restored { get; set; }
    public string Hardware { get; set; } = "";
}

/// <summary>
/// Everything the other profiles set, in one: each setting once, only what fits this PC's hardware, and nothing that is a
/// matter of taste without you picking it. Overclocking, undervolting and BIOS settings are never part of it.
/// </summary>
public static class MasterProfile
{
    public const string PowerId = "power.balanced-plan";
    private static string Folder => AppPaths.Sub("master-profile");

    public static MasterPlan Build(HardwareProfile hardware, Func<Tweak, TweakState> evaluate, Guid? activePlan, PlaybookCatalog? playbook = null, DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        var from = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var sources = new List<string>();
        var mentions = 0;
        void Add(string id, string profile) { mentions++; if (!from.TryGetValue(id, out var l)) from[id] = l = []; if (!l.Contains(profile)) l.Add(profile); }

        foreach (var p in TweakProfiles.BuiltIn(catalog).Where(p => !p.IsDefault)) { sources.Add(p.Name); foreach (var id in p.Tweaks) Add(id, p.Name); }
        // The playbook's own profiles use its own names. The same registry place and value is the same setting.
        var overlap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var elsewhere = new Dictionary<string, (CatalogTweak Tweak, List<string> From)>(StringComparer.OrdinalIgnoreCase);
        if (playbook != null)
        {
            var places = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var t in catalog.Categories.Where(c => c.App == null).SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && !t.Retired))
                foreach (var r in t.AllRegistryChanges()) places.TryAdd(Place(r.Path, r.Name, r.Delete ? null : r.Value), t.Id);
            foreach (var (pid, ids) in playbook.Profiles)
            {
                var name = "Playbook: " + playbook.ProfileNames.GetValueOrDefault(pid, pid);
                sources.Add(name);
                foreach (var t in ids.Select(playbook.Find).OfType<CatalogTweak>().Where(t => !t.Retired))
                {
                    var same = t.Values.Count > 0 ? t.Values.Select(v => places.GetValueOrDefault(Place(v.Key, v.Name, v.Delete ? null : v.Data))).Distinct().ToList() : [];
                    if (same is [{ } one]) { Add(one, name); continue; }
                    mentions++;
                    if (same.FirstOrDefault(x => x != null) is { } part) overlap[t.Id] = catalog.Find(part)!.Name;
                    if (!elsewhere.TryGetValue(t.Id, out var e)) elsewhere[t.Id] = e = (t, []);
                    e.From.Add(name);
                }
            }
        }

        var items = new List<MasterItem>();
        foreach (var t in catalog.Categories.Where(c => c.App == null).SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && !t.Retired))
        {
            var state = evaluate(t);
            var named = from.GetValueOrDefault(t.Id, []);
            var (use, why) = state.Status == TweakStatus.Unavailable ? (MasterUse.Excluded, state.Reason ?? "Not available on this PC")
                : t.Recommended switch
                {
                    true => (MasterUse.Included, "Recommended for most PCs"),
                    null => (MasterUse.Optional, "A matter of taste: tick it if you want it"),
                    _ => (MasterUse.Excluded, "Amethyst doesn't recommend it for most PCs. " + t.Impact),
                };
            items.Add(new() { Id = t.Id, Name = t.Name, Description = t.Description, Use = use, Reason = why.Trim(), From = named, Tweak = t, State = state });
        }
        // Two settings that rule each other out can't both be in: the recommended one stays.
        foreach (var i in items.Where(i => i.Use == MasterUse.Included).ToList())
            foreach (var other in i.Tweak!.Conflicts)
                if (items.FindIndex(x => x.Id == other && x.Use != MasterUse.Excluded) is >= 0 and var n && items[n].Id != i.Id)
                    items[n] = items[n] with { Use = MasterUse.Excluded, Reason = $"Conflicts with \"{i.Name}\", which is included" };

        var balanced = activePlan == PowerService.Balanced;
        items.Add(new()
        {
            Id = PowerId, Name = "Balanced power plan", IsPowerPlan = true, State = balanced ? TweakState.Applied : TweakState.NotApplied, From = ["Hardware detection"],
            Description = "Windows' own plan, which this processor's core parking and boost are designed around.",
            Use = hardware.NeedsBalancedPlan ? MasterUse.Included : MasterUse.Excluded,
            Reason = hardware.DualX3D ? "This processor only runs games on its 3D V-Cache cores with the Balanced plan" : hardware.Hybrid == true ? "This processor has performance and efficiency cores, which the Balanced plan is made for"
                : hardware.Battery ? "Keeps the battery lasting on a laptop" : "This PC works well with any plan, so yours is left as it is",
        });
        foreach (var (id, e) in elsewhere)
            items.Add(new() { Id = "playbook:" + id, Name = e.Tweak.Name, Description = e.Tweak.Description, Use = MasterUse.Excluded, From = e.From, State = new(TweakStatus.Unavailable), Reason = overlap.TryGetValue(id, out var o) ? $"Partly the same as \"{o}\". The playbook sets more than that, so PC Checker compares it on its own"
                    : "Only the playbook sets this. PC Checker compares it with your PC and can fix it there" });

        var hw = new List<string>
        {
            $"{(hardware.CpuName.Length > 0 ? hardware.CpuName : "Unknown processor")}: " + (hardware.DualX3D ? "two chiplets, one with 3D V-Cache" : hardware.Hybrid == true ? "performance and efficiency cores" : hardware.Hybrid == false ? "all cores are the same kind" : "core types unknown"),
        };
        hw.AddRange(hardware.Gpus.Select(g => $"{g.Name}: {(g.Vendor == GpuVendor.Nvidia ? "NVIDIA profiles are per game, so they stay on their own page" : "no driver settings are part of the profile")}"));
        hw.Add(hardware.Battery ? "Has a battery: settings that cost battery life are left out" : "No battery");
        var union = from.Count + elsewhere.Count;
        return new(hardware, items, sources, Math.Max(0, mentions - union), hw, activePlan is { } g2 ? PowerService.BuiltIn.GetValueOrDefault(g2) : null);
    }

    /// <summary>Reads this PC and works out what the profile means for it. Changes nothing.</summary>
    public static MasterPlan Current(ISystemReader pc, PlaybookCatalog? playbook, RegistryAccess? registry = null) => Build(pc.Hardware, new TweakEngine(registry).Evaluate, pc.ActivePlan, playbook);

    private static string Place(string key, string name, string? value) => $"{PlaybookVerifier.Normal(key)}|{name}={value ?? "(absent)"}";

    public static List<MasterRun> Runs() => Directory.EnumerateFiles(Folder, "*.json").Select(Json.Load<MasterRun>).OfType<MasterRun>().OrderByDescending(r => r.Applied).ToList();

    /// <summary>The latest application that wasn't restored.</summary>
    public static MasterRun? Latest() => Runs().FirstOrDefault(r => r.Restored == null);

    private static string FileFor(string id) => id.Length > 0 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? Path.Combine(Folder, id + ".json") : throw new ArgumentException("Invalid run id.");

    public sealed record Outcome(string? RunId, List<TweakResult> Results);

    public static async Task<Outcome> ApplyAsync(MasterProfileJob job, RegistryAccess registry, IProgress<JobProgress>? progress, CancellationToken ct, ISystemReader? pc = null, Func<Guid, Task>? setPlan = null)
    {
        pc ??= new WindowsReader(registry);
        var plan = Current(pc, null, registry);
        var engine = new TweakEngine(registry);
        var run = new MasterRun { Id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6], Applied = DateTime.Now, AppVersion = AppInfo.Version, Hardware = plan.Hardware.CpuName };
        var results = new List<TweakResult>();
        for (var i = 0; i < job.Tweaks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = plan.Items.FirstOrDefault(x => x.Tweak != null && x.Id == job.Tweaks[i]);
            if (item is not { Use: MasterUse.Included or MasterUse.Optional }) { results.Add(new(job.Tweaks[i], item?.Name ?? job.Tweaks[i], false, item?.Reason ?? "Not part of the Master Profile.")); continue; }
            progress?.Report(new(i, job.Tweaks.Count, item.Name));
            if (item.Applied) { results.Add(new(item.Id, item.Name, true, "Already applied.")); continue; }
            var r = engine.Apply(item.Tweak!);
            results.Add(r);
            if (r.Success) { run.Tweaks.Add(item.Id); Json.Save(FileFor(run.Id), run); }
        }
        if (job.PowerPlan)
        {
            var item = plan.Items.First(x => x.IsPowerPlan);
            if (item.Use != MasterUse.Included) results.Add(new(item.Id, item.Name, false, item.Reason));
            else if (item.Applied) results.Add(new(item.Id, item.Name, true, "Already active."));
            else
                try
                {
                    run.PreviousPlan = pc.ActivePlan;
                    await (setPlan ?? PowerService.SetActiveAsync)(PowerService.Balanced);
                    run.NewPlan = PowerService.Balanced;
                    results.Add(new(item.Id, item.Name, true, "Activated."));
                }
                catch (Exception ex) { results.Add(new(item.Id, item.Name, false, TweakEngine.Friendly(ex))); }
        }
        var changed = run.Tweaks.Count > 0 || run.NewPlan != null;
        if (changed) Json.Save(FileFor(run.Id), run);
        var failed = results.Count(r => !r.Success);
        OperationHistory.Add("Master Profile", "Applied the Amethyst Master Profile", failed == 0 ? OperationOutcome.Success : changed ? OperationOutcome.Partial : OperationOutcome.Failed,
            $"{run.Tweaks.Count} settings changed{(run.NewPlan != null ? ", power plan set to Balanced" : "")}{(failed > 0 ? $", {failed} failed" : "")}");
        return new(changed ? run.Id : null, results);
    }

    /// <summary>Undoes what one application changed, and only that: settings that were already in place before it stay.</summary>
    public static async Task<List<TweakResult>> RestoreAsync(string runId, RegistryAccess registry, Func<Guid, Task>? setPlan = null, Guid? activePlan = null)
    {
        var run = File.Exists(FileFor(runId)) ? Json.Load<MasterRun>(FileFor(runId)) : null;
        if (run == null) return [new(runId, "Master Profile", false, "That application isn't on record.")];
        if (run.Restored != null) return [new(runId, "Master Profile", false, "It was already restored.")];
        var engine = new TweakEngine(registry);
        var backups = BackupStore.All();
        var results = new List<TweakResult>();
        foreach (var id in Enumerable.Reverse(run.Tweaks))
        {
            if (DefinitionCatalog.Default.Find(id) is not { } t) { results.Add(new(id, id, false, "This version of Amethyst doesn't know it. Use Backups.")); continue; }
            results.Add(backups.ContainsKey(id) ? engine.Undo(t) : new(id, t.Name, true, "Already undone."));
        }
        if (run is { NewPlan: { } set, PreviousPlan: { } before })
            // Somebody chose another plan since: that choice wins.
            if ((activePlan ?? PowerService.ActivePlan()?.Id) != set) results.Add(new(PowerId, "Power plan", true, "Left alone: another plan was chosen since."));
            else
                try { await (setPlan ?? PowerService.SetActiveAsync)(before); results.Add(new(PowerId, "Power plan", true, "Previous plan activated.")); }
                catch (Exception ex) { results.Add(new(PowerId, "Power plan", false, TweakEngine.Friendly(ex))); }
        var ok = results.All(r => r.Success);
        if (ok) { run.Restored = DateTime.Now; Json.Save(FileFor(run.Id), run); }
        OperationHistory.Add("Master Profile", "Restored the settings from before the Master Profile", ok ? OperationOutcome.Success : OperationOutcome.Partial, $"{results.Count(r => r.Success)} of {results.Count} put back");
        return results;
    }
}
