using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Gpu;

/// <summary>A part of an NVIDIA driver package that is kept or left out as a whole.</summary>
public sealed class PackagePart
{
    public string Id { get; init; } = "";
    public string Name { get; init; } = "";
    public string Description { get; init; } = "";
    public string Consequence { get; init; } = "";
    /// <summary>Amethyst knows what it is. Otherwise only NVIDIA's own description of it is used.</summary>
    public bool Known { get; init; }
    public List<string> Folders { get; init; } = [];
    /// <summary>The names NVIDIA's installer knows its contents by.</summary>
    public HashSet<string> Packages { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Version { get; init; }
    public long Bytes { get; init; }
    public int Files { get; init; }
    /// <summary>Why it can't be left out. Null: it can.</summary>
    public string? Locked { get; set; }
    public bool Removable => Locked == null;
    /// <summary>Parts it doesn't work without, with where that is written.</summary>
    public Dictionary<string, string> Needs { get; } = [];
}

/// <summary>Graphics cards and Windows builds a package's driver is made for, read from its INF files.</summary>
public sealed class InfSupport
{
    private readonly List<(int MinBuild, int Device, string? Subsystem)> _rows = [];
    private readonly List<(string File, List<(int MinBuild, int Device, string? Subsystem)> Rows, List<int> Builds)> _files = [];
    public int Devices => _rows.Select(r => r.Device).Distinct().Count();
    public string? DriverVersion { get; private set; }
    public int? MinBuild => _files.SelectMany(f => f.Builds).DefaultIfEmpty(-1).Min() is >= 0 and var b ? b : null;

    public static InfSupport Read(IEnumerable<string> infs)
    {
        var s = new InfSupport();
        foreach (var f in infs) s.Add(Path.GetFileName(f), File.ReadAllText(f));
        return s;
    }

    internal void Add(string file, string text)
    {
        if (!text.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase)) return;
        DriverVersion ??= Regex.Match(text, @"^\s*DriverVer\s*=\s*[\d/]+\s*,\s*([\d.]+)", RegexOptions.Multiline | RegexOptions.IgnoreCase) is { Success: true } v ? SystemInfoService.NvidiaVersionFromWindows(v.Groups[1].Value) : null;
        var rows = new List<(int, int, string?)>();
        var builds = new List<int>();
        int? build = null; // null: not in a list of devices
        foreach (var line in text.Split('\n'))
        {
            var l = line.Trim();
            if (l.StartsWith('['))
            {
                build = Regex.Match(l, @"^\[[^\]]+\.NTamd64(?:\.[^\]]*?)?(?:\.\.\.(\d+))?\]", RegexOptions.IgnoreCase) is { Success: true } m ? m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 0 : null;
                continue;
            }
            if (build is not { } min || l.StartsWith(';')) continue;
            foreach (Match m in Regex.Matches(l, @"VEN_10DE&DEV_([0-9A-F]{4})(?:&SUBSYS_([0-9A-F]{8}))?", RegexOptions.IgnoreCase))
            {
                rows.Add((min, int.Parse(m.Groups[1].Value, NumberStyles.HexNumber), m.Groups[2].Success ? m.Groups[2].Value.ToUpperInvariant() : null));
                if (!builds.Contains(min)) builds.Add(min);
            }
        }
        if (rows.Count == 0) return;
        _rows.AddRange(rows);
        _files.Add((file, rows, builds));
    }

    /// <summary>
    /// Whether the driver is made for a card on a Windows build. Like Windows, each INF is read through its one list for the
    /// newest build that isn't newer than this one. Null when the package lists no cards at all.
    /// </summary>
    public bool? Supports(int device, string? subsystem, int windowsBuild)
    {
        if (_rows.Count == 0) return null;
        foreach (var (_, rows, builds) in _files)
        {
            var list = builds.Where(b => b <= windowsBuild).DefaultIfEmpty(-1).Max();
            if (rows.Any(r => r.MinBuild == list && r.Device == device && (r.Subsystem == null || subsystem != null && r.Subsystem.Equals(subsystem, StringComparison.OrdinalIgnoreCase)))) return true;
        }
        return false;
    }
}

/// <summary>An unpacked NVIDIA driver package: what is in it, what needs what, and what may be left out.</summary>
public sealed class NvidiaPackage
{
    public string Folder { get; init; } = "";
    public string? Version { get; init; }
    /// <summary>"NVIDIA App", "GeForce Experience" or "driver without a companion app".</summary>
    public string Generation { get; init; } = "";
    public bool Dch { get; init; }
    public List<PackagePart> Parts { get; init; } = [];
    public InfSupport Support { get; init; } = new();
    /// <summary>Why parts of this package can't be left out. Null: they can.</summary>
    public string? NotCustomizable { get; init; }
    public long Bytes => Parts.Sum(p => p.Bytes) + LooseBytes;
    public long LooseBytes { get; init; }
    public PackagePart? Part(string id) => Parts.FirstOrDefault(p => p.Id == id);

    // ---------- Reading ----------

    private sealed record Entry(string Name, bool Critical, bool NvApp, List<(string Type, string Package)> Dependencies);

    private static readonly string[] Ordering = ["after", "before", "uninstalls", "conflicts"];

    /// <summary>
    /// Works out a package from NVIDIA's own files: setup.cfg (the parts, which of them are critical and which belong to the
    /// NVIDIA App), each part's .nvi manifest (its name and what it requires) and the driver's INF files (cards and Windows
    /// builds). A package that isn't laid out as expected is still described, but nothing can be left out of it.
    /// </summary>
    public static NvidiaPackage Analyse(string folder)
    {
        if (!File.Exists(Path.Combine(folder, "setup.exe")) || !Directory.Exists(Path.Combine(folder, "Display.Driver")))
            throw new InvalidDataException("This isn't an NVIDIA graphics driver package: it has no setup.exe or no Display.Driver folder.");
        string? problem = null;
        XDocument? config = null;
        var configPath = Path.Combine(folder, "setup.cfg");
        try { config = File.Exists(configPath) ? DriverPackages.LoadXml(configPath) : null; }
        catch (System.Xml.XmlException ex) { Log.Warn("setup.cfg: " + ex.Message); }
        if (config?.Root?.Name.LocalName != "setup") { config = null; problem = "Its setup.cfg can't be read, so Amethyst can't tell what NVIDIA's installer needs."; }
        var entries = (config?.Descendants("sub-package") ?? []).Select(e => new Entry((string?)e.Attribute("name") ?? "", (string?)e.Attribute("disposition") == "critical",
            e.Descendants("bool").Any(b => (string?)b.Attribute("name") == "IsNvAppComponent" && (string?)b.Attribute("value") == "true"), Dependencies(e))).Where(e => e.Name.Length > 0).ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);

        var folders = Directory.GetDirectories(folder).Select(d => Path.GetFileName(d)!).Order(StringComparer.OrdinalIgnoreCase).ToList();
        if (!folders.Contains("NVI2", StringComparer.OrdinalIgnoreCase)) problem ??= "It doesn't have NVIDIA's installer in the place Amethyst knows (NVI2). This layout hasn't been checked.";
        var hasApp = folders.Any(f => f.StartsWith("NvApp", StringComparison.OrdinalIgnoreCase));
        var hasExperience = folders.Any(f => f.StartsWith("GFExperience", StringComparison.OrdinalIgnoreCase));
        var manifests = folders.ToDictionary(f => f, f => Manifests(Path.Combine(folder, f)), StringComparer.OrdinalIgnoreCase);
        if (manifests["Display.Driver"].Count == 0) problem ??= "The display driver has no manifest Amethyst can read.";

        // Group the folders into parts.
        var groups = new List<(ComponentRule? Rule, string Id, List<string> Folders)>();
        foreach (var f in folders)
        {
            var rule = NvidiaCatalog.Rules.FirstOrDefault(r => r.PackageFolders.Contains(f, StringComparer.OrdinalIgnoreCase));
            var names = manifests[f].Select(m => m.Name).ToList();
            // A folder Amethyst doesn't know, but which NVIDIA marks as part of its app.
            if (rule == null && hasApp && names.Count > 0 && names.All(n => entries[n].Any(e => e.NvApp))) rule = GpuCatalog.Find("nv.app");
            // The background container came with GeForce Experience before there was an NVIDIA App.
            if (rule?.Id == "nv.app" && !hasApp && hasExperience) rule = GpuCatalog.Find("nv.gfe");
            // Telemetry has a folder of its own, so it can be left out on its own.
            if (f.Equals("NvTelemetry", StringComparison.OrdinalIgnoreCase)) rule = GpuCatalog.Find("nv.telemetry.client");
            var id = rule?.Id ?? "nv.pkg:" + f;
            var group = groups.FirstOrDefault(g => g.Id == id);
            if (group.Folders == null) groups.Add((rule, id, [f])); else group.Folders.Add(f);
        }

        var parts = new List<PackagePart>();
        foreach (var (rule, id, items) in groups)
        {
            var found = items.SelectMany(f => manifests[f]).ToList();
            var (bytes, files) = Measure(items.Select(f => Path.Combine(folder, f)));
            var part = new PackagePart
            {
                Id = id, Name = rule?.Name ?? found.Select(m => m.Title).FirstOrDefault(t => t != null) ?? items[0], Folders = items, Bytes = bytes, Files = files, Known = rule != null, Version = found.Select(m => m.Version).FirstOrDefault(v => v != null),
                Description = rule?.Description ?? "Amethyst has no information about this part.", Packages = new(found.Select(m => m.Name), StringComparer.OrdinalIgnoreCase),
                Consequence = id switch { "nv.app" => "No overlay, recording, game optimisation or driver notices. The NVIDIA Control Panel keeps working.", "nv.hdaudio" => "Sound over HDMI and DisplayPort then depends on Windows' own sound driver, which can lack surround formats.", _ => rule?.Consequence ?? "Unknown." },
            };
            // PhysX and a separate Control Panel are protected on an installed PC, but NVIDIA's installer treats them as options.
            var optional = id is "nv.physx" or "nv.controlpanel";
            if (rule?.Category == ComponentCategory.Essential && !optional) part.Locked = rule.KeptReason;
            else if (found.SelectMany(m => entries[m.Name]).Any(e => e.Critical)) part.Locked = "NVIDIA's installer marks it as critical.";
            else if (found.Count == 0) part.Locked = "It has no manifest Amethyst can read, so what depends on it is unknown.";
            else if (problem != null) part.Locked = problem;
            parts.Add(part);
        }

        // What needs what. Only ties between parts of this package count.
        PackagePart? Owner(string package) => parts.FirstOrDefault(p => p.Packages.Contains(package));
        foreach (var part in parts)
        {
            var found = part.Folders.SelectMany(f => manifests[f]).ToList();
            var ties = found.SelectMany(m => m.Dependencies.Select(d => (d.Type, d.Package, m.Name))).Concat(found.SelectMany(m => entries[m.Name]).SelectMany(e => e.Dependencies.Select(d => (d.Type, d.Package, e.Name))));
            foreach (var (type, package, name) in ties)
                if (!Ordering.Contains(type, StringComparer.OrdinalIgnoreCase) && Owner(package) is { } other && other != part) part.Needs.TryAdd(other.Id, $"NVIDIA's manifest: {name} {type} {package}");
            if (part.Id != "nv.app" && parts.Any(p => p.Id == "nv.app") && part.Removable && part.Packages.Count > 0 && part.Packages.All(n => entries[n].Any(e => e.NvApp)))
                part.Needs.TryAdd("nv.app", "NVIDIA marks it as part of the NVIDIA App");
        }
        foreach (var needed in Closure(parts, parts.Where(p => !p.Removable).Select(p => p.Id)))
            if (parts.First(p => p.Id == needed) is { Locked: null } p) p.Locked = "A part that is always installed requires it.";

        // Current drivers carry the Control Panel inside the driver itself.
        var panel = Path.Combine(folder, "Display.Driver", "NVCPL");
        if (parts.All(p => p.Id != "nv.controlpanel") && Directory.Exists(panel))
        {
            var (bytes, files) = Measure([panel]);
            parts.Add(new PackagePart { Id = "nv.controlpanel", Name = "NVIDIA Control Panel", Known = true, Description = $"Driver settings: 3D settings, resolution, colour, G-SYNC. {Tweaks.Maintenance.FormatBytes(bytes)}, counted with the driver.", Files = files,
                Locked = "It is inside the display driver's own folder in this package, so it can't be left out without changing the driver." });
        }

        var support = InfSupport.Read(Directory.EnumerateFiles(Path.Combine(folder, "Display.Driver"), "*.inf"));
        var version = (string?)config?.Root?.Attribute("version");
        if (version?.Contains('$') == true) version = null;
        return new NvidiaPackage
        {
            Folder = folder, Version = version ?? support.DriverVersion, Generation = hasApp ? "NVIDIA App" : hasExperience ? "GeForce Experience" : "driver without a companion app", Dch = config?.Descendants("filter").Any(f => (string?)f.Attribute("name") == "isDCHPackage") == true,
            Parts = parts.OrderBy(p => p.Removable).ThenBy(p => !p.Known).ThenByDescending(p => p.Bytes).ToList(), Support = support, NotCustomizable = problem, LooseBytes = Directory.EnumerateFiles(folder).Sum(f => new FileInfo(f).Length),
        };
    }

    /// <summary>The ids and everything they need, directly or not.</summary>
    internal static HashSet<string> Closure(IReadOnlyCollection<PackagePart> parts, IEnumerable<string> ids)
    {
        var all = new HashSet<string>();
        var todo = new Queue<string>(ids);
        while (todo.TryDequeue(out var id))
            if (parts.FirstOrDefault(p => p.Id == id) is { } p && all.Add(id))
                foreach (var n in p.Needs.Keys) todo.Enqueue(n);
        return all;
    }

    private sealed record Manifest(string Name, string? Title, string? Version, List<(string Type, string Package)> Dependencies);

    private static List<(string, string)> Dependencies(XElement e) => e.Descendants("dependencies").SelectMany(d => d.Descendants("package"))
        // "when=uninstall" is about removing it later, not about installing.
        .Where(p => (string?)p.Attribute("when") != "uninstall").Select(p => ((string?)p.Attribute("type") ?? "", (string?)p.Attribute("package") ?? "")).Where(p => p.Item1.Length > 0 && p.Item2.Length > 0).ToList();

    private static List<Manifest> Manifests(string folder)
    {
        var list = new List<Manifest>();
        foreach (var f in Directory.EnumerateFiles(folder, "*.nvi", SearchOption.AllDirectories))
            try
            {
                var root = DriverPackages.LoadXml(f).Root;
                if (root?.Name.LocalName != "nvi" || (string?)root.Attribute("name") is not { Length: > 0 } name) continue;
                string? Resolve(string attribute)
                {
                    var text = (string?)root.Attribute(attribute);
                    if (text == null || Regex.Match(text, @"^\$\{\{(\w+)\}\}$") is not { Success: true } m) return text?.Contains('$') == true ? null : text;
                    var english = root.Descendants("localized").FirstOrDefault(l => (string?)l.Attribute("locale") == "0x0409")?.Elements("string") ?? [];
                    var value = (string?)english.Concat(root.Elements("strings").Elements("string")).FirstOrDefault(s => (string?)s.Attribute("name") == m.Groups[1].Value)?.Attribute("value");
                    return value?.Contains('$') == true ? null : value;
                }
                list.Add(new(name, Resolve("title"), Resolve("version"), Dependencies(root)));
            }
            catch (System.Xml.XmlException ex) { Log.Warn($"{f}: {ex.Message}"); }
        return list;
    }

    private static (long Bytes, int Files) Measure(IEnumerable<string> folders)
    {
        long bytes = 0;
        var files = 0;
        foreach (var f in folders.SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))) { bytes += new FileInfo(f).Length; files++; }
        return (bytes, files);
    }
}
