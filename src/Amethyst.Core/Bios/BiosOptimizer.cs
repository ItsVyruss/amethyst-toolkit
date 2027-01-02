using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

/// <summary>One setting of a matching profile, compared with what the BIOS has now.</summary>
public sealed class BiosRecommendation
{
    public required BiosFinding Finding { get; init; }
    public KnownBiosSetting Rule => Finding.Known!;
    public string Id => Rule.Id;
    public BiosProfile? Profile => Rule.Profile;
    public BiosRisk Risk { get; init; }
    /// <summary>Why it can't be chosen in a group; empty when it can.</summary>
    public string Hold { get; init; } = "";
    public bool Trusted => Profile?.Trusted != false;
    public bool CanChange => Finding.Change != null;
    /// <summary>Ticked by "Select all safe changes".</summary>
    public bool Safe => CanChange && Hold.Length == 0;
    public string Attribution => Profile == null ? "" : Profile.Title + (Profile.Origin switch { BiosProfileOrigin.Community => ", imported by you, not checked", BiosProfileOrigin.Official => ", official profile", _ => "" });
}

public sealed class BiosAnalysis
{
    public required BoardIdentity Board { get; init; }
    public List<BiosProfileMatched> Profiles { get; init; } = [];
    public List<BiosCoverage> Coverage { get; init; } = [];
    public List<BiosRecommendation> Items { get; init; } = [];
    public required BiosReview Review { get; init; }

    public List<BiosRecommendation> Changes => Items.Where(i => i.CanChange).ToList();
    public int AlreadyRight => Items.Count(i => i.Finding.State == BiosState.AlreadyOptimized);
    public int Unsupported => Items.Count(i => i.Finding.State == BiosState.Unsupported);
    /// <summary>Found, but left alone: no documented value, several values, or Amethyst can't read it for certain.</summary>
    public int Skipped => Items.Count - Changes.Count - AlreadyRight - Unsupported;

    /// <summary>Everything that stands in the way of writing exactly these together.</summary>
    public List<string> Problems(IReadOnlySet<string> chosen) => Blocked(chosen).Select(b => b.Why).ToList();

    private List<(string Id, string Why)> Blocked(IReadOnlySet<string> chosen)
    {
        var list = new List<(string, string)>();
        var byId = Items.ToDictionary(i => i.Id);
        // Right already, or right once these changes are made.
        bool Ready(string id) => !byId.TryGetValue(id, out var i) || i.Finding.State is BiosState.AlreadyOptimized or BiosState.Unsupported || i.Rule.Values.Count == 0 || (i.CanChange && chosen.Contains(id));
        var picked = Items.Where(i => i.CanChange && chosen.Contains(i.Id)).ToList();
        foreach (var i in picked)
        {
            foreach (var id in i.Rule.Requires.Where(id => !Ready(id))) list.Add((i.Id, $"{i.Finding.Title} needs {byId[id].Finding.Title} to be set right first. Choose that one too, or leave this one out."));
            foreach (var id in i.Rule.ConflictsWith.Where(id => !Ready(id))) list.Add((i.Id, $"{i.Finding.Title} doesn't work together with the current value of {byId[id].Finding.Title} ({byId[id].Finding.Current}). Change that one too, or leave this one out."));
        }
        foreach (var g in picked.GroupBy(i => i.Finding.Change!.Key, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(i => i.Finding.Change!.ToCode).Distinct().Count() > 1))
            list.Add((g.Last().Id, $"{string.Join(" and ", g.Select(i => i.Finding.Title))} want different values for the same BIOS setting."));
        return list;
    }

    /// <summary>The safe changes that also work together: one that needs something not in the group is left out.</summary>
    public HashSet<string> SafeSelection()
    {
        var chosen = Items.Where(i => i.Safe).Select(i => i.Id).ToHashSet();
        while (Blocked(chosen) is { Count: > 0 } blocked) chosen.Remove(blocked[0].Id);
        return chosen;
    }
}

/// <summary>
/// Turns an export into recommendations. The same export, board and profiles always give the same answer: there is no scoring
/// and no guessing, only rules from profiles that match and options the BIOS itself lists.
/// </summary>
public static class BiosOptimizer
{
    public static BiosAnalysis Analyze(NvramScript script, BoardIdentity board, BiosContext pc, IEnumerable<BiosProfile>? profiles = null)
    {
        var matches = BiosProfiles.Match(profiles ?? BiosProfiles.Load(), board);
        var review = BiosKnowledge.Review(script, pc, BiosProfiles.Merge(matches));
        return new BiosAnalysis
        {
            Board = board, Profiles = matches, Coverage = BiosProfiles.Coverage(matches, board), Review = review,
            Items = review.Findings.Select(f => Judge(f, board)).ToList(),
        };
    }

    private static BiosRecommendation Judge(BiosFinding f, BoardIdentity board)
    {
        var rule = f.Known!;
        var risk = f.Setting != null ? BiosRisks.Classify(f.Setting.Name, f.Setting.Kind == NvramKind.Number).Item1 : BiosRisk.Low;
        if (rule.Risk > risk) risk = rule.Risk.Value;
        var hold = f.Change == null ? ""
            : rule.Profile?.Trusted == false ? "It comes from a profile you imported, which Amethyst hasn't checked."
            : board.Ambiguous ? "Your board isn't clearly identified yet."
            : rule.Security || BiosRisks.IsSecurity(f.Setting!.Name) ? "It belongs to security, so it is decided on its own."
            : risk == BiosRisk.High || rule.Policy == BiosPolicy.Review || BiosKnowledge.NeedsOwnConfirmation(f.Setting.Name) ? "It can affect how the PC starts or runs, so it is decided on its own."
            : f.State == BiosState.UserCustomized ? "Somebody changed it from the board's default, maybe on purpose."
            : f.Setting.IsDefault != true ? "The BIOS doesn't say what its default is, so it may have been set on purpose."
            : "";
        if (f.Change != null)
        {
            f.Change.Source = rule.Profile == null ? "BIOS Optimizer" : "BIOS Optimizer: " + rule.Profile.Title;
            if (risk > f.Change.Risk) (f.Change.Risk, f.Change.RiskReason) = (risk, rule.Downside);
        }
        return new BiosRecommendation { Finding = f, Risk = risk, Hold = hold };
    }

    public static string Label(BiosRelevance r) => r switch
    {
        BiosRelevance.Performance => "Performance", BiosRelevance.Compatibility => "Compatibility", BiosRelevance.Security => "Security", BiosRelevance.Convenience => "Convenience", _ => "No measurable performance benefit",
    };
}

/// <summary>What was asked for and what the BIOS did with it, to send in with a profile. No serial numbers, names or addresses.</summary>
public static class BiosReport
{
    public static string Build(BoardIdentity board, BiosApplyRecord? run, NvramScript? script) => JsonSerializer.Serialize(new
    {
        report = "amethyst-bios-compatibility", schema = 1, app = AppInfo.Version, date = DateTime.Now.ToString("yyyy-MM-dd"),
        board = new { board.Maker, board.Model, board.BoardCode, board.Revision, board.Chipset, board.Platform }, bios = new { vendor = board.Facts.BiosVendor, version = board.Facts.BiosVersion, date = board.Facts.BiosDate, hiiCrc32 = script?.HiiCrc32, scewin = script?.UtilityVersion, settings = script?.Settings.Count },
        cpu = new { name = board.Facts.CpuName, architecture = board.CpuArchitecture },
        results = run?.Changes.Select(c => new { name = c.Change.Name, key = c.Change.Key, from = c.Change.From, to = c.Change.To, status = c.Status }),
        confirmedAfterRestart = run?.ConfirmedAt != null, messages = run?.Problems,
    }, Json.Options);
}
