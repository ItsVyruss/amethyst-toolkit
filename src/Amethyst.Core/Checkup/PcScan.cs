using System.Diagnostics;
using System.Text.Json.Serialization;
using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Checkup;

/// <param name="Unavailable">Why the whole area couldn't be read; null when it was.</param>
public sealed record AreaResult(CheckArea Area, List<CheckItem> Items, string? Unavailable = null)
{
    [JsonIgnore] public CheckScore Score => CheckScore.Of(Items);
    [JsonIgnore] public int Recommended => Items.Count(i => i.IsProblem && !i.UserChoice);
    [JsonIgnore] public int InPlace => Items.Count(i => i.Status == CheckStatus.Applied && !i.UserChoice);
    [JsonIgnore] public int Unverified => Items.Count(i => i.Status == CheckStatus.Unverifiable && !i.OneTime && !i.UserChoice);
    public int Count(CheckStatus s) => Items.Count(i => i.Status == s && !i.UserChoice);
    [JsonIgnore] public int Completed => Items.Count(i => i.Status is not (CheckStatus.Unverifiable or CheckStatus.Unsupported));
}

public sealed class MasterStatus
{
    public int Applied { get; set; }
    public int Included { get; set; }
    public DateTime? LastApplied { get; set; }
}

public sealed class ScanReport
{
    public DateTime Finished { get; set; }
    public double Seconds { get; set; }
    public string AppVersion { get; set; } = "";
    public int WindowsBuild { get; set; }
    public bool Elevated { get; set; }
    public List<AreaResult> Areas { get; set; } = [];
    public PlaybookVerification? Playbook { get; set; }
    /// <summary>Why no playbook was checked.</summary>
    public string? NoPlaybook { get; set; }
    public MasterStatus Master { get; set; } = new();
    /// <summary>When the BIOS settings used here were read.</summary>
    public DateTime? BiosRead { get; set; }

    [JsonIgnore] public IEnumerable<CheckItem> Items => Areas.SelectMany(a => a.Items);

    /// <summary>
    /// Everything but comfort settings and privacy: those are choices, and counting them would let a tidy taskbar pass for a
    /// faster PC. Each has a score of its own.
    /// </summary>
    [JsonIgnore] public CheckScore Score => CheckScore.Of(Areas.Where(a => a.Area is not (CheckArea.Qol or CheckArea.Privacy)).SelectMany(a => a.Items), Areas.Count(a => a.Unavailable != null));

    public AreaResult Area(CheckArea a) => Areas.FirstOrDefault(x => x.Area == a) ?? new(a, []);
}

/// <summary>
/// Reads this PC once, when asked, and compares it with the playbook, the documented BIOS values and a few checks of its own.
/// It changes nothing and leaves nothing running. A part that fails is reported as unavailable; the rest carries on.
/// </summary>
public static class PcScan
{
    private static string File => Path.Combine(AppPaths.Sub("checkup"), "last-scan.json");

    /// <summary>The last scan of this PC, or null. Shown with its time: it is what was true then.</summary>
    public static ScanReport? Last()
    {
        var r = System.IO.File.Exists(File) ? Json.Load<ScanReport>(File) : null;
        return r is { Areas.Count: > 0 } ? r : null;
    }

    public static readonly string[] Stages = ["Windows and hardware", "Playbook", "Windows settings", "Graphics", "Network", "Security", "BIOS", "Score"];

    public static ScanReport Run(IProgress<JobProgress>? progress = null, CancellationToken ct = default, RegistryAccess? registry = null, bool save = true)
    {
        var clock = Stopwatch.StartNew();
        var pc = new WindowsReader(registry);
        // Each stage is worth 100 steps; the playbook reports how far through its entries it is.
        void At(int stage, string? what = null, double part = 0) { ct.ThrowIfCancellationRequested(); progress?.Report(new((int)(stage * 100 + part * 100), Stages.Length * 100, what ?? "Checking " + Stages[stage].ToLowerInvariant().Replace("bios", "the BIOS"))); }

        At(0, "Reading Windows and the hardware");
        pc.Warm();
        var items = new List<CheckItem>();
        var unavailable = new Dictionary<CheckArea, string>();
        void Part(CheckArea area, Func<IEnumerable<CheckItem>> read)
        {
            try { items.AddRange(read()); }
            catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("Scan, " + area, ex); unavailable.TryAdd(area, ex.Message); }
        }
        Part(CheckArea.Hardware, () => SystemChecks.HardwareChecks(pc));

        At(1);
        PlaybookVerification? playbook = null;
        PlaybookCatalog? catalog = null;
        string? noPlaybook = null;
        try
        {
            var entry = Choose();
            if (entry == null) noPlaybook = "No playbook is in Amethyst's library. Import one on the Playbooks page.";
            else
            {
                playbook = VerifyPlaybook(entry, pc, registry, ct, (done, of) => { if (done % 20 == 0) At(1, $"Checking {entry.Title}: entry {done} of {of}", of == 0 ? 0 : (double)done / of); });
                catalog = PlaybookCatalog.Load(Path.Combine(PlaybookLibrary.ExtractedDir(entry.Id, entry.ActiveVersion), "Executables"));
                items.AddRange(playbook.Selected.Select(c => c.Item));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException) { Log.Error("Scan, playbook", ex); noPlaybook = "The playbook couldn't be read: " + ex.Message; }

        At(2);
        Part(CheckArea.Performance, () => SystemChecks.WindowsChecks());
        var covered = Covered(playbook);
        Part(CheckArea.Qol, () => SystemChecks.TweakChecks(new TweakEngine(registry), DefinitionCatalog.Default, covered));
        At(3);
        Part(CheckArea.Gpu, () => SystemChecks.GpuChecks(pc));
        At(4);
        Part(CheckArea.Network, () => SystemChecks.NetworkChecks(pc));
        At(5);
        Part(CheckArea.Security, () => SystemChecks.SecurityChecks(pc));
        At(6);
        DateTime? biosRead = null;
        try
        {
            var (bios, read, why) = BiosChecks(BiosStore.LoadCurrent(), BiosStore.CurrentInfo, Scewin.Locate(), BiosStore.BootTime);
            items.AddRange(bios);
            biosRead = read;
            if (why != null) unavailable[CheckArea.Bios] = why;
        }
        catch (Exception ex) { Log.Error("Scan, BIOS", ex); unavailable[CheckArea.Bios] = ex.Message; }

        At(7, "Working out the score");
        var master = new MasterStatus();
        try
        {
            var plan = MasterProfile.Current(pc, catalog, registry);
            master = new() { Applied = plan.AppliedCount, Included = plan.IncludedCount, LastApplied = MasterProfile.Latest()?.Applied };
        }
        catch (Exception ex) { Log.Error("Scan, Master Profile", ex); }

        var report = new ScanReport
        {
            Finished = DateTime.Now, Seconds = clock.Elapsed.TotalSeconds, AppVersion = AppInfo.Version, WindowsBuild = pc.Build, Elevated = Admin.IsElevated, Playbook = playbook, NoPlaybook = noPlaybook, Master = master, BiosRead = biosRead,
            Areas = Enum.GetValues<CheckArea>().Select(a => new AreaResult(a, items.Where(i => i.Area == a).ToList(), unavailable.GetValueOrDefault(a))).ToList(),
        };
        progress?.Report(new(Stages.Length * 100, Stages.Length * 100, "Done"));
        if (save) Json.Save(File, report);
        return report;
    }

    /// <summary>The playbook to compare with: the one applied last, or Amethyst's own when none was.</summary>
    public static PlaybookEntry? Choose()
    {
        var all = PlaybookLibrary.All();
        return all.Where(p => p.LastApplied != null).OrderByDescending(p => p.LastApplied).FirstOrDefault() ?? all.FirstOrDefault(p => p.Title.Contains("Amethyst", StringComparison.OrdinalIgnoreCase)) ?? all.FirstOrDefault();
    }

    /// <summary>Checks one playbook, working out first which options it was applied with and how that is known.</summary>
    public static PlaybookVerification VerifyPlaybook(PlaybookEntry entry, ISystemReader pc, RegistryAccess? registry = null, CancellationToken ct = default, Action<int, int>? progress = null, string? logFolder = null)
    {
        var parsed = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion);
        var run = PlaybookExecutor.LatestRun(entry.Id, entry.ActiveVersion);
        var evidence = PlaybookEvidence.None;
        string origin;
        HashSet<string> options, disabled = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? recorded = null;
        if (run != null)
        {
            evidence = new(run.Finished, run.Options.ToHashSet(), "Amethyst's own record");
            origin = $"The options you applied with Amethyst on {run.Finished:d}.";
            options = new(run.Options, StringComparer.OrdinalIgnoreCase);
            disabled.UnionWith(run.Actions.Where(a => a.Outcome == ActionOutcome.Disabled).Select(a => a.Key));
            recorded = run.Actions.Where(a => a.Outcome == ActionOutcome.Applied).Select(a => a.Key).ToHashSet();
        }
        else
        {
            var catalog = PlaybookCatalog.Load(Path.Combine(parsed.Root, "Executables"));
            // Only Amethyst's own playbook writes that log.
            if (catalog.ServiceGroups.Count > 0) evidence = PlaybookEvidence.FromLog(logFolder ?? PlaybookEvidence.DefaultLogFolder, parsed, catalog);
            if (evidence.LastRun != null)
            {
                options = new(evidence.Options, StringComparer.OrdinalIgnoreCase);
                var silent = parsed.Actions.Where(a => a.Options.Count > 0 && !a.Options[0].StartsWith('!') && ScriptCall.Parse(a.P("command")) == null).Select(a => a.Options[0]).Distinct().Where(o => !options.Contains(o)).ToList();
                origin = $"Worked out from the log the playbook wrote on {evidence.LastRun:d}, because it wasn't applied with Amethyst."
                         + (silent.Count > 0 ? $" These options leave no trace in it and are not checked: {string.Join(", ", silent)}." : "");
            }
            else
            {
                options = new(entry.SelectedOptions, StringComparer.OrdinalIgnoreCase);
                disabled.UnionWith(entry.DisabledActions);
                origin = "The options selected on the Playbooks page. There is no record that the playbook was ever applied here.";
            }
        }
        return new PlaybookVerifier(pc) { Claims = Claims(registry) }.Verify(parsed, entry.Id, entry.Title, entry.ActiveVersion, options, disabled, true, evidence, recorded, origin, ct, progress);
    }

    /// <summary>What each switch you turned on in Amethyst last wrote, by place.</summary>
    private static Dictionary<string, (string, string)> Claims(RegistryAccess? registry)
    {
        var claims = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        var engine = new TweakEngine(registry);
        foreach (var id in BackupStore.All().Keys)
            if (DefinitionCatalog.Default.Find(id) is { Kind: TweakKind.Toggle } t && engine.Evaluate(t).Status == TweakStatus.Applied)
                foreach (var r in t.AllRegistryChanges().Where(r => !r.Delete && r.Value != null)) claims[PlaybookVerifier.PlaceOf(r.Path, r.Name)] = (r.Value!, t.Name);
        return claims;
    }

    private static HashSet<string> Covered(PlaybookVerification? v) =>
        v == null ? [] : v.Selected.Where(c => c.Item.Status is not (CheckStatus.Unsupported or CheckStatus.Unverifiable)).SelectMany(c => c.Places).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>The BIOS part, from the settings read last. Reading them needs SCEWIN and administrator rights, so the scan doesn't do that by itself.</summary>
    internal static (List<CheckItem> Items, DateTime? Read, string? Unavailable) BiosChecks(NvramScript? script, BiosSnapshotInfo? info, ScewinTool? tool, DateTime boot, BiosContext? context = null)
    {
        if (script == null || info == null)
            return ([], null, tool is { Usable: true } ? "The BIOS settings haven't been read yet. That needs administrator rights, so it is a step of its own on the BIOS page."
                : "Amethyst reads BIOS settings through AMI's SCEWIN, which isn't set up here. The BIOS page explains how.");
        // Whatever was saved in the BIOS setup since then isn't in it.
        var stale = info.Created < boot;
        var review = BiosKnowledge.Review(script, context ?? BiosContext.Current());
        var items = review.Findings.Select(f => new CheckItem
        {
            Id = "bios." + f.Known!.Id, Title = f.Title, Area = CheckArea.Bios, Expected = f.Recommended.Length > 0 ? f.Recommended : "Depends on your parts", Current = f.Current.Length > 0 ? f.Current : "Not listed",
            Status = stale && f.State != BiosState.Unsupported ? CheckStatus.Unverifiable : f.State switch
            {
                BiosState.AlreadyOptimized => CheckStatus.Applied, BiosState.OptimizationAvailable or BiosState.UserCustomized or BiosState.Default when f.Known.Values.Count > 0 => CheckStatus.NotApplied,
                BiosState.PotentiallyConflicting => CheckStatus.Conflicting, BiosState.Unsupported => CheckStatus.Unsupported, _ => CheckStatus.Unverifiable,
            },
            Detail = stale && f.State != BiosState.Unsupported ? $"Read on {info.Created:g}, before the last restart. Read the BIOS again to be sure." : f.Detail,
            Why = $"{f.Known.Why} {f.Known.Benefit}".Trim(), Drawback = f.Known.Downside, Restart = "Restart", UserChoice = f.State == BiosState.UserCustomized || f.Known.Values.Count == 0, Source = f.Known.Source,
            Fix = FixKind.Page, FixTarget = "bios", FixText = "Review it on the BIOS page. Nothing in the BIOS changes without its own confirmation.",
        }).ToList();
        return (items, info.Created, null);
    }
}
