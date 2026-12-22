using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tweaks;

/// <summary>A named set of tweaks. It lists what is switched on; tweaks it doesn't mention are left alone.</summary>
public sealed class TweakProfile
{
    public const int CurrentSchema = 1;

    public int Schema { get; set; } = CurrentSchema;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public List<string> Tweaks { get; set; } = [];
    public DateTime? Created { get; set; }
    public string? AppVersion { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public bool BuiltIn { get; set; }
    /// <summary>"Windows Default": applying it undoes everything Amethyst holds a backup for.</summary>
    [System.Text.Json.Serialization.JsonIgnore] public bool IsDefault => BuiltIn && Id == TweakProfiles.DefaultId;
}

/// <summary>What applying a profile would do on this PC.</summary>
public sealed class ProfilePlan
{
    public List<Tweak> Apply { get; } = [];
    public List<Tweak> Undo { get; } = [];
    public List<Tweak> AlreadyApplied { get; } = [];
    public List<(Tweak Tweak, string Reason)> Unavailable { get; } = [];
    /// <summary>Applied by Amethyst but not part of the profile. Reverted only if the user asks for that.</summary>
    public List<Tweak> Extra { get; } = [];
    /// <summary>Ids the profile lists that this version of Amethyst doesn't offer.</summary>
    public List<string> Unknown { get; } = [];
    public bool HasChanges => Apply.Count + Undo.Count > 0;
}

/// <summary>Built-in and saved tweak profiles: listing, planning, detecting, saving, importing and exporting.</summary>
public static class TweakProfiles
{
    public const string DefaultId = "windows-default";
    private const int MaxFileBytes = 1024 * 1024, MaxName = 60, MaxDescription = 400;

    private static string Folder => AppPaths.Sub("profiles");

    /// <summary>
    /// The built-in profiles. Their ids date from 0.5.0 and are used by history and the last-applied dates, so a
    /// renamed profile keeps its id: recommended = Amethyst Default, gaming = Amethyst Competitive, low-background =
    /// Amethyst Minimal Idle.
    /// </summary>
    public static List<TweakProfile> BuiltIn(DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        var recommended = catalog.Categories.Where(c => c.Group == "windows").SelectMany(c => c.Tweaks)
            .Where(t => t.Recommended == true && !t.Retired && t.Kind == TweakKind.Toggle).Select(t => t.Id).ToList();
        return
        [
            new() { Id = DefaultId, BuiltIn = true, Name = "Windows Default", Description = "Undoes every tweak Amethyst applied, using the original values it saved." },
            new()
            {
                Id = "recommended", BuiltIn = true, Name = "Amethyst Default", Description = "Every Windows tweak Amethyst recommends for most PCs: mainly privacy settings, with a few interface fixes.",
                Tweaks = recommended,
            },
            new()
            {
                Id = "gaming", BuiltIn = true, Name = "Amethyst Competitive", Description = "Fewer interruptions and steady mouse movement while playing. It does not claim higher frame rates.",
                Tweaks = ["gaming.mouse-acceleration", "gaming.sticky-keys", "gaming.game-bar-controller", "explorer.widgets", "updates.active-hours", "updates.delivery-optimization"],
            },
            new()
            {
                Id = "low-background", BuiltIn = true, Name = "Amethyst Minimal Idle",
                Description = "Turns off background data collection, Store app background work, Widgets and update sharing. Store apps such as mail or alarms may stop notifying you while closed.",
                Tweaks = ["privacy.background-apps", "privacy.diagtrack-service", "privacy.diagnostic-data", "privacy.activity-history", "privacy.app-launch-tracking", "explorer.widgets", "updates.delivery-optimization"],
            },
            new()
            {
                Id = "max-performance", BuiltIn = true, Name = "Amethyst Maximum Performance",
                Description = "The least visual and background work Windows can be set to with low or moderate risk: no window effects, no Store app background work, no Widgets, no telemetry service, steady mouse movement. Clock speeds and search indexing stay as they are, and it does not claim higher frame rates.",
                Tweaks = ["performance.window-animations", "performance.taskbar-animations", "performance.transparency", "performance.menu-delay", "privacy.background-apps", "privacy.diagtrack-service", "explorer.widgets",
                    "updates.delivery-optimization", "gaming.mouse-acceleration", "gaming.sticky-keys", "gaming.game-bar-controller"],
            },
            new()
            {
                Id = "productivity", BuiltIn = true, Name = "Productivity", Description = "Fewer prompts and surprise restarts, visible file extensions and quicker menus.",
                Tweaks = ["explorer.file-extensions", "explorer.open-this-pc", "explorer.lock-screen-tips", "privacy.suggested-content", "privacy.feedback-requests", "performance.menu-delay", "gaming.sticky-keys", "updates.active-hours"],
            },
        ];
    }

    public static List<TweakProfile> Saved() =>
        Directory.EnumerateFiles(Folder, "*.json").Select(f => Json.Load<TweakProfile>(f)).Where(p => p is { Name.Length: > 0 }).OrderBy(p => p!.Name, StringComparer.CurrentCultureIgnoreCase).ToList()!;

    public static List<TweakProfile> All() => [.. BuiltIn(), .. Saved()];

    /// <summary>
    /// Compares a profile with the PC. <paramref name="states"/> holds the current state of every tweak and
    /// <paramref name="backedUp"/> the ids Amethyst has originals for (so only its own changes are ever undone).
    /// </summary>
    public static ProfilePlan Plan(TweakProfile profile, IReadOnlyDictionary<string, TweakState> states, IReadOnlySet<string> backedUp, bool revertOthers = false, DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        var plan = new ProfilePlan();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in profile.Tweaks.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var t = catalog.Find(id);
            if (t == null || t.Retired || t.Kind != TweakKind.Toggle) { plan.Unknown.Add(id); continue; }
            wanted.Add(t.Id);
            var s = states.GetValueOrDefault(t.Id, TweakState.NotApplied);
            if (s.Status == TweakStatus.Unavailable) plan.Unavailable.Add((t, s.Reason ?? "Not available on this PC"));
            else if (s.Status == TweakStatus.Error) plan.Unavailable.Add((t, "Couldn't read its current values"));
            else if (s.Status == TweakStatus.Applied) plan.AlreadyApplied.Add(t);
            else plan.Apply.Add(t);
        }
        foreach (var t in catalog.Categories.SelectMany(c => c.Tweaks).Where(t => t.Kind == TweakKind.Toggle && backedUp.Contains(t.Id) && !wanted.Contains(t.Id)))
        {
            if (states.GetValueOrDefault(t.Id, TweakState.NotApplied).Status is not (TweakStatus.Applied or TweakStatus.Partial)) continue;
            plan.Extra.Add(t);
            if (revertOthers || profile.IsDefault) plan.Undo.Add(t);
        }
        return plan;
    }

    /// <summary>
    /// The profile this PC matches: every tweak it lists that is available here is applied. The one with the most
    /// tweaks wins. Null when none matches (a custom mix, or nothing applied).
    /// </summary>
    public static TweakProfile? Detect(IReadOnlyDictionary<string, TweakState> states, IEnumerable<TweakProfile> profiles, DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        return profiles.Where(p => !p.IsDefault)
            .Select(p => (Profile: p, Status: p.Tweaks.Where(id => catalog.Find(id) is { Retired: false }).Select(id => states.GetValueOrDefault(id, TweakState.NotApplied).Status)
                .Where(s => s != TweakStatus.Unavailable).ToList()))
            .Where(x => x.Status.Count > 0 && x.Status.All(s => s == TweakStatus.Applied))
            .OrderByDescending(x => x.Status.Count).Select(x => x.Profile).FirstOrDefault();
    }

    /// <summary>What a profile changed that can be put back: its tweaks with a saved original that are in place now.</summary>
    public static List<Tweak> Restorable(TweakProfile profile, IReadOnlyDictionary<string, TweakState> states, IReadOnlySet<string> backedUp, DefinitionCatalog? catalog = null) =>
        profile.Tweaks.Distinct(StringComparer.OrdinalIgnoreCase).Select((catalog ?? DefinitionCatalog.Default).Find).OfType<Tweak>()
            .Where(t => backedUp.Contains(t.Id) && states.GetValueOrDefault(t.Id, TweakState.NotApplied).Status is TweakStatus.Applied or TweakStatus.Partial).ToList();

    public static TweakProfile Create(string name, string description, IEnumerable<string> tweakIds) => new()
    {
        Id = Guid.NewGuid().ToString("N")[..12], Name = Trim(name, MaxName), Description = Trim(description, MaxDescription),
        Tweaks = tweakIds.Distinct().ToList(), Created = DateTime.Now, AppVersion = AppInfo.Version,
    };

    public static void Save(TweakProfile profile)
    {
        if (profile.BuiltIn) throw new InvalidOperationException("Built-in profiles can't be changed. Save a copy instead.");
        Json.Save(FileFor(profile.Id), profile);
    }

    public static void Delete(TweakProfile profile)
    {
        if (!profile.BuiltIn) File.Delete(FileFor(profile.Id));
    }

    public static void Export(TweakProfile profile, string path) => Json.Save(path, profile);

    /// <summary>
    /// Reads and checks a profile file, then stores it under a new id, so an import never replaces a profile you
    /// have. A profile can only name tweaks Amethyst already offers; it can't bring registry values of its own.
    /// </summary>
    public static TweakProfile Import(string path, out List<string> notes, DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        notes = [];
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("The file is too large to be a profile.");
        TweakProfile? p;
        try { p = JsonSerializer.Deserialize<TweakProfile>(File.ReadAllText(path), Json.Options); }
        catch (JsonException) { throw new InvalidDataException("The file isn't an Amethyst profile (it isn't valid JSON)."); }
        if (p?.Tweaks == null || string.IsNullOrWhiteSpace(p.Name)) throw new InvalidDataException("The file isn't an Amethyst profile.");
        if (p.Schema > TweakProfile.CurrentSchema) throw new InvalidDataException("This profile was made by a newer version of Amethyst. Update Amethyst to use it.");
        var known = new List<string>();
        foreach (var id in p.Tweaks.Where(i => i != null).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var t = catalog.Find(id);
            if (t == null) notes.Add($"Skipped \"{Trim(id, 80)}\": this version of Amethyst doesn't have it.");
            else if (t.Retired) notes.Add($"Skipped {t.Name}: it was removed from Amethyst. {t.RetiredReason}");
            else if (t.Kind != TweakKind.Toggle) notes.Add($"Skipped {t.Name}: maintenance tasks can't be part of a profile.");
            else known.Add(t.Id);
        }
        if (known.Count == 0) throw new InvalidDataException("None of the tweaks in this profile exist in this version of Amethyst.");
        var names = All().Select(x => x.Name).ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var name = Trim(p.Name, MaxName);
        for (var n = 2; names.Contains(name); n++) name = $"{Trim(p.Name, MaxName - 5)} ({n})";
        var copy = Create(name, p.Description ?? "", known);
        Save(copy);
        return copy;
    }

    private static string FileFor(string id)
    {
        if (id.Length == 0 || !id.All(char.IsAsciiLetterOrDigit)) throw new ArgumentException("Invalid profile id.");
        return Path.Combine(Folder, id + ".json");
    }

    private static string Trim(string s, int max)
    {
        s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
        return s.Length <= max ? s : s[..max].TrimEnd();
    }
}
