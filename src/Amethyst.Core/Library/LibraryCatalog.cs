using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Library;

/// <summary>One thing in the Playbook: a tweak, a one-time action or a tool. It refers to the definition, never copies it.</summary>
public sealed class LibraryEntry
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    public required string Path { get; init; }
    /// <summary>Other places it is listed as well. It is still one item with one state.</summary>
    public IReadOnlyList<string> Also { get; init; } = [];
    public required IReadOnlyList<string> Tags { get; init; }
    public Tweak? Tweak { get; init; }
    public Tool? Tool { get; init; }
    /// <summary>The Amethyst version that introduced it.</summary>
    public string Since { get; init; } = "";

    public Risk Risk => Tweak?.Risk ?? Risk.Safe;
    public string? Requires => Tweak?.Requires ?? Tool?.Requires;
    public string Breadcrumb => Taxonomy.Breadcrumb(Path);
    public bool IsIn(string node) => Taxonomy.Within(Path, node) || Also.Any(a => Taxonomy.Within(a, node));

    /// <summary>The place to group it under when a node is shown: its own if that lies inside, else the listing that does.</summary>
    public string PathWithin(string? node) => node == null || Taxonomy.Within(Path, node) ? Path : Also.FirstOrDefault(a => Taxonomy.Within(a, node)) ?? Path;

    /// <summary>Registry value names, services and commands: what someone who knows the technical name searches for.</summary>
    public string TechnicalNames => Tweak == null ? Tool!.Target
        : string.Join(' ', Tweak.Registry.Select(r => $"{r.Name} {r.Path}").Concat(Tweak.Services.Select(s => s.Name)).Concat(Tweak.Steps.Select(s => s.Describe())));
}

public enum LibrarySort { Category, Name, RecentlyAdded, RecentlyChanged, AppliedFirst, NotAppliedFirst, RecommendedFirst, RiskHighFirst, RiskLowFirst }

public enum CompatibilityFilter { Any, ThisPc, Windows10, Windows11 }

/// <summary>What the list shows. Null or empty parts don't filter.</summary>
public sealed record LibraryFilter
{
    /// <summary>all, todo, applied, notApplied, attention, updated, restart, unsupported, tools.</summary>
    public string Status { get; init; } = "all";
    public string? Node { get; init; }
    public Risk? Risk { get; init; }
    public CompatibilityFilter Compatibility { get; init; }
    public bool? Reversible { get; init; }
    public string? Tag { get; init; }
    public IReadOnlyList<string> Words { get; init; } = [];

    /// <summary>How many of the optional filters (not status, place or words) are on.</summary>
    public int Extra => (Risk != null ? 1 : 0) + (Compatibility != CompatibilityFilter.Any ? 1 : 0) + (Reversible != null ? 1 : 0) + (Tag != null ? 1 : 0);
}

/// <summary>What is known about an entry on this PC right now.</summary>
public readonly record struct EntryState(TweakState State, bool HasBackup, DateTime? Changed, bool DefinitionUpdated);

/// <summary>
/// Everything in the Playbook, built once from the tweak definitions and the tool catalog, with the filters and
/// sort orders all lists share.
/// </summary>
public static class LibraryCatalog
{
    private static IReadOnlyList<LibraryEntry>? _all;
    private static Dictionary<string, LibraryEntry>? _byId;

    public static IReadOnlyList<LibraryEntry> All => _all ??= Build(DefinitionCatalog.Default);
    public static LibraryEntry? Find(string id) => (_byId ??= All.ToDictionary(e => e.Id)).GetValueOrDefault(id);

    public static IReadOnlyList<LibraryEntry> Build(DefinitionCatalog catalog) =>
        catalog.Categories.SelectMany(c => c.Tweaks).DistinctBy(t => t.Id).Select(From)
            .Concat(ToolCatalog.All.Select(t => new LibraryEntry { Id = t.Id, Name = t.Name, Description = t.Description, Path = t.Place, Also = t.Also ?? [], Tags = Tags.Sort(t.Tags), Tool = t, Since = "0.6.0" })).ToList();

    private static LibraryEntry From(Tweak t)
    {
        var p = t.Placement ??= Categorizer.Place(t);
        return new() { Id = t.Id, Name = t.Name, Description = t.Description, Path = p.Path, Also = p.Also, Tags = p.Tags, Tweak = t, Since = t.Since };
    }

    public static bool Matches(LibraryEntry e, EntryState s, LibraryFilter f)
    {
        if (f.Node != null && !e.IsIn(f.Node)) return false;
        // Retired tweaks only appear while Amethyst's own change is still in place, so it can be undone.
        if (e.Tweak is { Retired: true } && !(s.HasBackup && s.State.Status is TweakStatus.Applied or TweakStatus.Partial)) return false;
        if (!MatchesStatus(e, s, f.Status)) return false;
        if (f.Risk is { } risk && (e.Tweak == null || e.Risk != risk)) return false;
        if (f.Reversible is { } reversible && (e.Tweak == null || (e.Tweak.Kind == TweakKind.Toggle) != reversible)) return false;
        if (f.Tag != null && !e.Tags.Contains(f.Tag)) return false;
        if (!MatchesCompatibility(e, s, f.Compatibility)) return false;
        if (f.Words.Count == 0) return true;
        var text = $"{e.Name} {e.Description} {e.Breadcrumb} {string.Join(' ', e.Tags)} {e.Tweak?.Impact} {e.TechnicalNames}";
        return f.Words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private static bool MatchesStatus(LibraryEntry e, EntryState s, string status)
    {
        if (status == "all") return true;
        if (e.Tweak is not { } t) return status == "tools";
        var state = s.State.Status;
        var toggle = t.Kind == TweakKind.Toggle;
        return status switch
        {
            "applied" => toggle && state == TweakStatus.Applied,
            "notApplied" => toggle && state is TweakStatus.NotApplied or TweakStatus.Partial,
            "todo" => IsTodo(t, s.State),
            "attention" => state is TweakStatus.Partial or TweakStatus.Error,
            "updated" => s.DefinitionUpdated,
            "restart" => t.Restart != RestartRequirement.None,
            "unsupported" => state == TweakStatus.Unavailable,
            _ => false,
        };
    }

    private static bool MatchesCompatibility(LibraryEntry e, EntryState s, CompatibilityFilter c) => c switch
    {
        CompatibilityFilter.ThisPc => s.State.Status != TweakStatus.Unavailable && HardwareFacts.Has(e.Requires),
        CompatibilityFilter.Windows10 => e.Tweak == null || e.Tweak.MinBuild < 22000,
        CompatibilityFilter.Windows11 => e.Tweak == null || e.Tweak.MaxBuild is 0 or >= 22000,
        _ => true,
    };

    /// <summary>A recommended toggle that isn't fully in place.</summary>
    public static bool IsTodo(Tweak t, TweakState s) => t.Kind == TweakKind.Toggle && !t.Retired && t.Recommended == true && s.Status is TweakStatus.NotApplied or TweakStatus.Partial;

    /// <summary>
    /// Applied by an older version whose definition set other values: applying again brings it up to date. Backups
    /// from before 0.5.0 don't say what was written, so they never count.
    /// </summary>
    public static bool IsUpdated(Tweak t, TweakBackup? backup) =>
        backup is { Intended.Count: > 0 } && t is { Retired: false, Kind: TweakKind.Toggle } && !t.AllRegistryChanges().Select(c => c.ToString()).ToHashSet().SetEquals(backup.Intended);

    /// <summary>Sorts by the chosen order; ties fall back to the name. <see cref="LibrarySort.Category"/> keeps the taxonomy's order, tweaks before tools.</summary>
    public static IEnumerable<T> Sort<T>(IEnumerable<T> items, LibrarySort sort, Func<T, LibraryEntry> entry, Func<T, EntryState> state, string? node = null)
    {
        int Applied(T i) => entry(i).Tweak is not { Kind: TweakKind.Toggle } ? 2 : state(i).State.Status == TweakStatus.Applied ? 0 : 1;
        int NotApplied(T i) => entry(i).Tweak is not { Kind: TweakKind.Toggle } ? 2 : state(i).State.Status == TweakStatus.Applied ? 1 : 0;
        int RiskOf(T i) => entry(i).Tweak == null ? -1 : (int)entry(i).Risk;
        IOrderedEnumerable<T> o = sort switch
        {
            LibrarySort.Name => items.OrderBy(_ => 0),
            LibrarySort.RecentlyAdded => items.OrderByDescending(i => Version.TryParse(entry(i).Since, out var v) ? v : new Version(0, 0)),
            LibrarySort.RecentlyChanged => items.OrderByDescending(i => state(i).Changed ?? DateTime.MinValue),
            LibrarySort.AppliedFirst => items.OrderBy(Applied),
            LibrarySort.NotAppliedFirst => items.OrderBy(NotApplied),
            LibrarySort.RecommendedFirst => items.OrderBy(i => entry(i).Tweak is { Recommended: true, Retired: false } ? 0 : 1),
            LibrarySort.RiskHighFirst => items.OrderByDescending(RiskOf),
            LibrarySort.RiskLowFirst => items.OrderBy(i => entry(i).Tweak == null ? int.MaxValue : (int)entry(i).Risk),
            _ => items.OrderBy(i => Position(entry(i).PathWithin(node))).ThenBy(i => entry(i).Tweak == null ? 1 : 0),
        };
        return o.ThenBy(i => entry(i).Name, StringComparer.CurrentCultureIgnoreCase);
    }

    private static readonly Dictionary<string, int> Positions = Taxonomy.Categories.Append(Taxonomy.UnsortedNode).SelectMany(c => c.SelfAndDescendants()).Select((n, i) => (n.Path, i)).ToDictionary(x => x.Path, x => x.i);
    private static int Position(string path) => Positions.GetValueOrDefault(path, int.MaxValue);
}
