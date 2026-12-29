using System.Text.Json;
using System.Text.RegularExpressions;

namespace Amethyst.Core.Playbooks;

/// <summary>A registry value a catalog entry sets or deletes. <see cref="Same"/> and <see cref="SameMissing"/>: other states that mean the same to Windows.</summary>
public sealed record CatalogValue(string Key, string Name, object? Value, string Kind, bool Delete, bool RequireKey, IReadOnlyList<object?> Same, bool SameMissing)
{
    /// <summary>The wanted data in the form <see cref="Registry.RegistryAccess"/> uses.</summary>
    public string Data => Encode(Value);

    internal static string Encode(object? v) => v switch
    {
        byte[] b => Convert.ToHexString(b), List<object?> l => string.Join('\0', l), long n => n < 0 ? ((uint)n).ToString() : n.ToString(), _ => v?.ToString() ?? "",
    };
}

/// <summary>A setting that isn't a plain registry value: a service, a task, a power plan value…</summary>
public sealed record CatalogSetting(string Kind, string Target, string Value);

/// <summary>One tweak from the playbook's own catalog.</summary>
public sealed class CatalogTweak
{
    public required string Id { get; init; }
    public string Name { get; init; } = "";
    public string Category { get; init; } = "";
    public string Tier { get; init; } = "";
    public string Option { get; init; } = "";
    public string Description { get; init; } = "";
    public string Benefit { get; init; } = "";
    public string Drawback { get; init; } = "";
    public string Source { get; init; } = "";
    public string Restart { get; init; } = "";
    public int MinBuild { get; init; }
    public int MaxBuild { get; init; }
    public bool DesktopOnly { get; init; }
    public IReadOnlyList<string> When { get; init; } = [];
    public IReadOnlyList<string> Conflicts { get; init; } = [];
    public List<CatalogValue> Values { get; } = [];
    public List<CatalogSetting> Settings { get; } = [];
    /// <summary>Script blocks, as text: the parts of the entry that are code and so are never run here.</summary>
    public string? Test { get; init; }
    public string? Requires { get; init; }
    public string? ValuesCode { get; set; }
    public string? SettingsCode { get; set; }
    /// <summary>Part of it could not be read as data.</summary>
    public bool Incomplete { get; set; }
    public bool Retired => Tier == "Retired";
}

/// <summary>
/// The tweak catalog and lists that Amethyst's playbook carries next to its scripts, read as data (<see cref="PsData"/>).
/// They say what each "run this script" action sets, so the PC can be compared with it. No script is run.
/// </summary>
public sealed class PlaybookCatalog
{
    public List<CatalogTweak> Tweaks { get; } = [];
    /// <summary>Service groups: name → start type, in the playbook's order.</summary>
    public Dictionary<string, List<KeyValuePair<string, int>>> ServiceGroups { get; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ProtectedServices { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> TasksOff { get; } = [];
    public List<string> TasksOn { get; } = [];
    public List<string> FeaturesOff { get; } = [];
    public List<string> NetworkKeywords { get; } = [];
    /// <summary>Profile id → tweak ids.</summary>
    public Dictionary<string, List<string>> Profiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> ProfileNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Problems { get; } = [];
    private readonly Dictionary<string, (Guid Subgroup, Guid Setting)> _power = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, CatalogTweak>? _byId;

    public CatalogTweak? Find(string id) => (_byId ??= Tweaks.GroupBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase)).GetValueOrDefault(id);
    public (Guid Subgroup, Guid Setting)? Power(string name) => _power.TryGetValue(name, out var p) ? p : null;

    /// <summary>Reads the lists in a playbook's Executables folder. A playbook without them gives an empty catalog.</summary>
    public static PlaybookCatalog Load(string executables)
    {
        var c = new PlaybookCatalog();
        void Read(string file, Action<string> use)
        {
            var path = Path.Combine(executables, file);
            if (!File.Exists(path)) return;
            try { use(File.ReadAllText(path)); }
            catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException or JsonException) { c.Problems.Add($"{file}: {ex.Message}"); }
        }

        var vars = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        Read(Path.Combine("Modules", "Amethyst.Providers.ps1"), t =>
        {
            foreach (var name in new[] { "AmPlanBalanced", "AmPlanHigh" }) if (PsData.Assignment(t, name) is string s) vars[name] = s;
            if (PsData.Assignment(t, "AmPowerIds") is not PsMap ids) return;
            foreach (var k in ids.Keys)
                if (ids.Text(k).Split('|') is [var a, var b] && Guid.TryParse(a, out var sub) && Guid.TryParse(b, out var setting)) c._power[k] = (sub, setting);
        });
        Read("TweakCatalog.ps1", t => { if (PsData.Assignment(t, "AmTweaks", vars) is List<object?> l) c.AddTweaks(l, vars); });
        var folder = Path.Combine(executables, "Catalog");
        if (Directory.Exists(folder))
            foreach (var f in Directory.EnumerateFiles(folder, "*.ps1").Order(StringComparer.OrdinalIgnoreCase))
                Read(Path.Combine("Catalog", Path.GetFileName(f)), t => c.AddTweaks(PsData.Statements(t, vars), vars));

        Read("ServiceList.ps1", t =>
        {
            if (PsData.Assignment(t, "AmServiceGroups") is PsMap groups)
                foreach (var g in groups.Keys)
                    if (groups[g] is PsMap m) c.ServiceGroups[g] = m.Keys.Where(k => m[k] is long).Select(k => KeyValuePair.Create(k, m.Int(k))).ToList();
            if (PsData.Assignment(t, "AmProtectedServices") is List<object?> p) c.ProtectedServices.UnionWith(p.OfType<string>());
        });
        Read("Tasks.ps1", t =>
        {
            if (PsData.Assignment(t, "tasks") is List<object?> off) c.TasksOff.AddRange(off.OfType<string>());
            if (PsData.Assignment(t, "reEnable") is List<object?> on) c.TasksOn.AddRange(on.OfType<string>());
        });
        Read("Features.ps1", t => { if (PsData.Assignment(t, "features") is PsMap m) c.FeaturesOff.AddRange(m.Keys); });
        Read("Network.ps1", t => { if (PsData.Assignment(t, "keywords") is List<object?> l) c.NetworkKeywords.AddRange(l.OfType<string>()); });
        Read(Path.Combine("Config", "profiles.json"), t =>
        {
            using var doc = JsonDocument.Parse(t);
            foreach (var p in doc.RootElement.GetProperty("profiles").EnumerateArray())
            {
                var id = p.GetProperty("id").GetString()!;
                c.Profiles[id] = p.GetProperty("tweaks").EnumerateArray().Select(x => x.GetString()!).ToList();
                c.ProfileNames[id] = p.TryGetProperty("name", out var n) ? n.GetString() ?? id : id;
            }
        });
        return c;
    }

    private void AddTweaks(IEnumerable<object?> entries, IReadOnlyDictionary<string, object?> vars)
    {
        foreach (var e in entries)
        {
            if (e is not PsMap m || m.Text("Id").Length == 0) { if (e is PsMap) Problems.Add("A catalog entry has no Id."); continue; }
            var t = new CatalogTweak
            {
                Id = m.Text("Id"), Name = m.Text("Name"), Category = m.Text("Category"), Tier = m.Text("Tier"), Option = m.Text("Option"), Description = m.Text("Description"),
                Benefit = m.Text("Benefit"), Drawback = m.Text("Drawback"), Source = m.Text("Source"), Restart = m.Text("Restart"), MinBuild = m.Int("MinBuild"), MaxBuild = m.Int("MaxBuild"),
                DesktopOnly = m["DesktopOnly"] is true, When = m.Strings("When"), Conflicts = m.Strings("Conflicts"),
                Test = (m["Test"] as PsBlock)?.Text.Trim(), Requires = (m["Requires"] as PsBlock)?.Text.Trim(),
            };
            foreach (var r in m.List("Reg"))
                if (r is PsCall { Name: "New-AmReg" } call && ToValue(call) is { } v) t.Values.Add(v); else t.Incomplete = true;
            foreach (var s in m.List("Settings"))
                if (s is PsCall { Name: "New-AmSet" } call && call.Args is [string kind, string target, string value]) t.Settings.Add(new(kind, target, value)); else t.Incomplete = true;
            if (m["RegFrom"] is PsBlock rf) t.ValuesCode = rf.Text;
            if (m["SettingsFrom"] is PsBlock sf && !Expand(t, sf.Text, vars)) t.SettingsCode = sf.Text;
            Tweaks.Add(t);
        }
    }

    private static CatalogValue? ToValue(PsCall c)
    {
        if (c.Args.Count < 2 || c.Args[0] is not string key || c.Args[1] is not string name || c.Args.Any(a => a is PsUnknown or PsBlock)) return null;
        var value = c.Args.Count > 2 ? c.Args[2] : c.Named.GetValueOrDefault("Value");
        var type = (c.Args.Count > 3 ? c.Args[3] : c.Named.GetValueOrDefault("Type")) as string ?? "DWord";
        var delete = c.Has("Delete");
        if (!delete && value == null) return null;
        var same = c.Named.GetValueOrDefault("Same") switch { null => new List<object?>(), List<object?> l => l, var x => [x] };
        return new(key, name, value, type.ToLowerInvariant() switch { "expandstring" => "expandString", "multistring" => "multiString", var k => k }, delete, c.Has("RequireKey"), same, c.Has("SameMissing"));
    }

    /// <summary>
    /// A generated list is still data when it only calls the catalog's own helpers with literal values. Anything with logic
    /// of its own isn't, and is left as code.
    /// </summary>
    private static bool Expand(CatalogTweak t, string code, IReadOnlyDictionary<string, object?> vars)
    {
        var made = new List<CatalogSetting>();
        foreach (var s in PsData.Statements(code, vars))
        {
            if (s is not PsCall c || c.Args.Any(a => a is PsUnknown or PsBlock)) return false;
            var names = c.Args.FirstOrDefault() switch { string one => [one], List<object?> l => l.OfType<string>().ToList(), _ => new List<string>() };
            if (names.Count == 0 || c.Args.Count < 2) return false;
            var value = CatalogValue.Encode(c.Args[1]);
            var kind = c.Name switch { "New-AmTaskSet" => "task", "New-AmFeatureSet" => "feature", "New-AmServiceSet" => "service", "New-AmPowerSet" => "powerset", "New-AmNicSet" => "nic", _ => null };
            if (kind == null) return false;
            foreach (var n in names) made.Add(new(kind, kind == "powerset" ? n + "|" + (c.Args.Count > 2 ? c.Args[2] as string : "ac") : n, value));
        }
        t.Settings.AddRange(made);
        return made.Count > 0;
    }
}

/// <summary>The script an action runs: <c>&amp; .\Services.ps1 -Group Default; …</c>.</summary>
public sealed record ScriptCall(string Script, IReadOnlyDictionary<string, string> Args)
{
    public string this[string name] => Args.GetValueOrDefault(name, "");

    public static ScriptCall? Parse(string? command)
    {
        if (command == null || Regex.Match(command, @"&\s+\.\\([\w.\-]+\.ps1)([^;]*)", RegexOptions.IgnoreCase) is not { Success: true } m) return null;
        var args = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match a in Regex.Matches(m.Groups[2].Value, @"-([A-Za-z]\w*)(?:\s+(?:'((?:[^']|'')*)'|([^\s'\-][^\s]*)))?"))
            args[a.Groups[1].Value] = a.Groups[2].Success ? a.Groups[2].Value.Replace("''", "'") : a.Groups[3].Value;
        return new(m.Groups[1].Value, args);
    }
}
