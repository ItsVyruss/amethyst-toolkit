using System.Reflection;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tweaks;

/// <summary>Loads the tweak definition JSON files compiled into Amethyst.Core and validates them.</summary>
public sealed class DefinitionCatalog
{
    public IReadOnlyList<TweakCategory> Categories { get; }
    public IReadOnlyList<string> Problems { get; }
    private readonly Dictionary<string, Tweak> _byId;

    private DefinitionCatalog(List<TweakCategory> categories, List<string> problems)
    {
        Categories = categories.OrderBy(c => c.Order).ThenBy(c => c.Title).ToList();
        Problems = problems;
        _byId = categories.SelectMany(c => c.Tweaks).GroupBy(t => t.Id).ToDictionary(g => g.Key, g => g.First());
    }

    private static DefinitionCatalog? _default;
    public static DefinitionCatalog Default => _default ??= LoadEmbedded();

    public Tweak? Find(string id) => _byId.GetValueOrDefault(id);

    public IEnumerable<TweakCategory> ByGroup(string group) => Categories.Where(c => c.Group == group);

    public static DefinitionCatalog LoadEmbedded()
    {
        var asm = typeof(DefinitionCatalog).Assembly;
        var sources = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith("definitions/") && n.EndsWith(".json"))
            .Select(n => (n, ReadResource(asm, n)));
        return Load(sources);
    }

    public static DefinitionCatalog Load(IEnumerable<(string Name, string Json)> sources)
    {
        var categories = new List<TweakCategory>();
        var problems = new List<string>();
        foreach (var (name, json) in sources)
        {
            try
            {
                var cat = JsonSerializer.Deserialize<TweakCategory>(json, Json.Options)
                          ?? throw new InvalidDataException("empty file");
                cat.SourceFile = name;
                foreach (var t in cat.Tweaks) t.Category = cat;
                categories.Add(cat);
            }
            catch (Exception ex)
            {
                problems.Add($"{name}: {ex.Message}");
            }
        }
        problems.AddRange(Validate(categories));
        foreach (var p in problems) Log.Warn("Definition problem: " + p);
        return new DefinitionCatalog(categories, problems);
    }

    /// <summary>Checks the rules contributors must follow (see docs/ADDING_TWEAKS.md).</summary>
    public static List<string> Validate(IEnumerable<TweakCategory> categories)
    {
        var problems = new List<string>();
        var ids = new HashSet<string>();
        var all = categories.SelectMany(c => c.Tweaks.Select(t => (c, t))).ToList();
        foreach (var (c, t) in all)
        {
            var where = $"{c.SourceFile} / {t.Id}";
            if (string.IsNullOrWhiteSpace(t.Id)) problems.Add($"{c.SourceFile}: a tweak has no id");
            else if (!ids.Add(t.Id)) problems.Add($"{where}: duplicate id");
            if (string.IsNullOrWhiteSpace(t.Name)) problems.Add($"{where}: missing name");
            if (string.IsNullOrWhiteSpace(t.Description)) problems.Add($"{where}: missing description");
            if (t.Retired)
            {
                if (string.IsNullOrWhiteSpace(t.RetiredReason)) problems.Add($"{where}: a retired tweak needs a retiredReason");
                if (t.Recommended == true) problems.Add($"{where}: a retired tweak cannot be recommended");
                if (t.Kind != TweakKind.Toggle) problems.Add($"{where}: only toggles can be retired; delete retired actions");
            }
            problems.AddRange(ValidateAudit(t).Select(p => $"{where}: {p}"));
            if (t.Kind == TweakKind.Toggle)
            {
                if (!t.Registry.Any() && !t.Services.Any()) problems.Add($"{where}: a toggle needs registry or service changes");
                if (t.Steps.Any()) problems.Add($"{where}: toggles cannot have steps; use kind 'action'");
            }
            else if (!t.Steps.Any()) problems.Add($"{where}: an action needs steps");

            foreach (var r in t.AllRegistryChanges())
            {
                try { Registry.RegistryLocation.Parse(r.Path); Registry.RegistryAccess.TextToKind(r.Type); }
                catch (Exception ex) { problems.Add($"{where}: {ex.Message}"); }
                if (!r.Delete && r.Value == null) problems.Add($"{where}: {r.Path}\\{r.Name} has no value");
                if (!r.Delete && r.Value != null && r.Default != null && r.Value == r.Default)
                    problems.Add($"{where}: {r.Name} value equals its default, so the tweak would always look applied");
            }
            foreach (var s in t.Steps)
            {
                var set = new[] { s.Builtin, s.Exe, s.PowerShell }.Count(x => x != null);
                if (set != 1) problems.Add($"{where}: each step needs exactly one of builtin, exe, powerShell");
                if (s.Builtin != null && !Maintenance.Builtins.Contains(s.Builtin)) problems.Add($"{where}: unknown builtin '{s.Builtin}'");
            }
        }
        var known = ids;
        foreach (var (c, t) in all)
            foreach (var conflict in t.Conflicts.Where(x => !known.Contains(x)))
                problems.Add($"{c.SourceFile} / {t.Id}: conflicts with unknown id '{conflict}'");
        foreach (var c in categories)
            foreach (var p in c.Presets)
            {
                foreach (var id in p.Tweaks.Where(x => !c.Tweaks.Any(t => t.Id == x)))
                    problems.Add($"{c.SourceFile}: preset '{p.Id}' lists '{id}', which is not in this file");
                foreach (var id in p.Tweaks.Where(x => c.Tweaks.Any(t => t.Id == x && t.Retired)))
                    problems.Add($"{c.SourceFile}: preset '{p.Id}' lists retired tweak '{id}'");
            }
        return problems;
    }

    /// <summary>Every offered tweak says how it works and what to expect; only proven ones may be recommended.</summary>
    private static IEnumerable<string> ValidateAudit(Tweak t)
    {
        if (t.Audit == AuditClass.Unrated) yield return "missing 'audit' class";
        if (t.Source != null && !(Uri.TryCreate(t.Source, UriKind.Absolute, out var u) && u.Scheme == "https")) yield return "'source' must be an https link";
        if (t.Retired) yield break;
        if (string.IsNullOrWhiteSpace(t.Technical)) yield return "missing 'technical' explanation";
        if (string.IsNullOrWhiteSpace(t.Effect)) yield return "missing 'effect'";
        if (t.Audit > AuditClass.Unverified) yield return $"classed as {t.Audit}, so it must be retired";
        if (t.Audit == AuditClass.Unverified && t.Recommended == true) yield return "an unverified tweak cannot be recommended";
    }

    private static string ReadResource(Assembly asm, string name)
    {
        using var s = asm.GetManifestResourceStream(name)!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}
