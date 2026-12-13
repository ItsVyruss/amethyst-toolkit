using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

public sealed class BiosPresetEntry
{
    /// <summary>The setup question's name as SCEWIN exports it (case and extra spaces don't matter).</summary>
    public string Name { get; set; } = "";
    /// <summary>Option label (e.g. "Disabled"), "[code]" for an exact option, or a number.</summary>
    public string Value { get; set; } = "";
    public string? Note { get; set; }
    /// <summary>Optional heading the entry is listed under (from "# --- Heading ---" lines in text configs).</summary>
    public string? Section { get; set; }
    /// <summary>The change starts unticked in the review: only for some PCs (see the note), so you choose it.</summary>
    public bool OptIn { get; set; }
}

public sealed class BiosPreset
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>Performance, Gaming, Memory, CPU, Boot, Power Management, or Custom.</summary>
    public string Category { get; set; } = "Custom";
    public string Description { get; set; } = "";
    /// <summary>"AMD", "Intel" or "Any".</summary>
    public string Platform { get; set; } = "Any";
    /// <summary>Optional regular expression the CPU name must match (e.g. dual-CCD X3D chips only).</summary>
    public string? CpuMatch { get; set; }
    public string? CpuMatchText { get; set; }
    /// <summary>Where the setting names were checked against a real export.</summary>
    public string? VerifiedOn { get; set; }
    /// <summary>Who wrote the preset, when it isn't Amethyst's own.</summary>
    public string? Author { get; set; }
    /// <summary>
    /// Never change overclocking settings (clocks, ratios, voltages, memory timings and training, PBO, EXPO), even if
    /// the preset lists one: they're left exactly as found. See <see cref="BiosRisks.IsOverclock"/>.
    /// </summary>
    public bool PreserveOverclocks { get; set; }
    public List<BiosPresetEntry> Settings { get; set; } = [];

    [JsonIgnore] public bool Bundled { get; set; }
    [JsonIgnore] public string? FilePath { get; set; }
}

public enum PresetEntryStatus { WillChange, AlreadySet, NotFound, ValueNotOffered, NotEditable }

public sealed class PresetEntryCheck
{
    public BiosPresetEntry Entry { get; init; } = new();
    public PresetEntryStatus Status { get; init; }
    public string Detail { get; init; } = "";
    public List<BiosChange> Changes { get; init; } = [];
}

public enum PresetFit { Compatible, Partial, Incompatible }

public sealed class PresetCheck
{
    public PresetFit Fit { get; init; }
    public string Summary { get; init; } = "";
    /// <summary>Why the preset can't be used at all on this PC (platform, CPU, nothing found).</summary>
    public string? Blocker { get; init; }
    public List<PresetEntryCheck> Entries { get; init; } = [];
    public List<BiosChange> Changes => Entries.SelectMany(e => e.Changes).ToList();
}

public static class BiosPresets
{
    public static readonly string[] Categories = ["Performance", "Gaming", "Memory", "CPU", "Boot", "Power Management", "Custom"];

    private static string CustomDir => AppPaths.Sub("bios", "presets");

    public static List<BiosPreset> All() => Bundled().Concat(Custom()).ToList();

    public static List<BiosPreset> Bundled()
    {
        var asm = typeof(BiosPresets).Assembly;
        var list = new List<BiosPreset>();
        foreach (var name in asm.GetManifestResourceNames().Where(n => n.StartsWith("bios/") && n.EndsWith(".json")).Order())
        {
            using var stream = asm.GetManifestResourceStream(name)!;
            var preset = System.Text.Json.JsonSerializer.Deserialize<BiosPreset>(stream, Json.Options);
            if (preset == null) continue;
            preset.Bundled = true;
            list.Add(preset);
        }
        return list;
    }

    public static List<BiosPreset> Custom()
    {
        var list = new List<BiosPreset>();
        foreach (var file in Directory.EnumerateFiles(CustomDir, "*.json").Order())
        {
            var preset = Json.Load<BiosPreset>(file);
            if (preset == null) continue;
            preset.FilePath = file;
            list.Add(preset);
        }
        return list;
    }

    public static BiosPreset SaveCustom(BiosPreset preset)
    {
        if (string.IsNullOrWhiteSpace(preset.Id)) preset.Id = "custom-" + Guid.NewGuid().ToString("N")[..8];
        if (!Categories.Contains(preset.Category)) preset.Category = "Custom";
        preset.Bundled = false;
        preset.FilePath = Path.Combine(CustomDir, Safe(preset.Id) + ".json");
        Json.Save(preset.FilePath, preset);
        return preset;
    }

    public static void DeleteCustom(BiosPreset preset)
    {
        if (preset.Bundled || preset.FilePath == null) throw new InvalidOperationException("Built-in presets can't be deleted.");
        File.Delete(preset.FilePath);
    }

    public static void Export(BiosPreset preset, string path) => Json.Save(path, preset);

    /// <summary>
    /// Imports a preset: Amethyst's .json, or a text config (see <see cref="ParseText"/>),
    /// the format other SCEWIN tools use. It's saved as a custom preset; nothing is applied.
    /// </summary>
    public static BiosPreset Import(string path)
    {
        BiosPreset preset;
        if (path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            preset = Json.Load<BiosPreset>(path) ?? throw new InvalidDataException("The file isn't a preset.");
        }
        else
        {
            preset = ParseText(File.ReadAllLines(path), Path.GetFileNameWithoutExtension(path));
        }
        if (preset.Settings.Count == 0) throw new InvalidDataException("The preset has no settings.");
        if (string.IsNullOrWhiteSpace(preset.Title)) preset.Title = Path.GetFileNameWithoutExtension(path);
        foreach (var e in preset.Settings.Where(e => string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.Value)).ToList())
            throw new InvalidDataException("Every preset entry needs a setting name and a value.");
        preset.Id = "";
        return SaveCustom(preset);
    }

    private static readonly Regex SectionLine = new(@"^-{2,}\s*(?<name>.*?)\s*-{2,}$");
    private static readonly Regex Field = new(@"^(?<key>\w+)\s*=\s*""?(?<value>.*?)""?$");

    /// <summary>
    /// Reads a text config: one <c>Setting name | Value</c> per line, optionally followed by
    /// <c>| WARN="note"</c>. <c># --- Heading ---</c> starts a section; other <c>#</c> or <c>//</c> lines are
    /// comments, the first two of which become the description.
    /// </summary>
    public static BiosPreset ParseText(IEnumerable<string> lines, string title)
    {
        var preset = new BiosPreset { Title = title, Category = "Custom" };
        var comments = new List<string>();
        string? section = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#') || line.StartsWith("//"))
            {
                var text = line.TrimStart('#', '/').Trim();
                if (SectionLine.Match(text) is { Success: true } m) section = m.Groups["name"].Value;
                else if (text.Length > 0) comments.Add(text);
                continue;
            }
            var parts = line.Split('|').Select(p => p.Trim()).ToArray();
            if (parts.Length < 2 || parts[0].Length == 0) throw new InvalidDataException($"This line isn't \"Setting | Value\": {line}");
            var entry = new BiosPresetEntry { Name = parts[0], Value = parts[1], Section = section };
            foreach (var extra in parts.Skip(2))
            {
                var f = Field.Match(extra);
                if (f.Success && f.Groups["key"].Value.Equals("WARN", StringComparison.OrdinalIgnoreCase)) entry.Note = f.Groups["value"].Value;
                else if (extra.Length > 0) entry.Note = entry.Note == null ? extra : entry.Note + " " + extra;
            }
            preset.Settings.Add(entry);
        }
        preset.Description = string.Join(" ", comments.Take(2));
        return preset;
    }

    /// <summary>
    /// Matches a preset against the settings read from this PC. Names are matched exactly (ignoring case and
    /// spacing); a value is only used if this BIOS offers it. A setting that appears more than once (the same
    /// question in several places) gets every copy changed, each listed separately in the preview.
    /// </summary>
    public static PresetCheck Check(BiosPreset preset, NvramScript current, BiosHardware hardware)
    {
        string? blocker = null;
        if (!preset.Platform.Equals("Any", StringComparison.OrdinalIgnoreCase) && !preset.Platform.Equals(hardware.CpuVendor, StringComparison.OrdinalIgnoreCase))
            blocker = $"This preset is for {preset.Platform} systems; this PC has {(hardware.CpuVendor.Length > 0 ? hardware.CpuVendor : "an unknown")} CPU.";
        else if (preset.CpuMatch is { Length: > 0 } cpuMatch && !Regex.IsMatch(hardware.CpuName, cpuMatch, RegexOptions.IgnoreCase))
            blocker = $"This preset is only for {preset.CpuMatchText ?? "specific CPUs"}; this PC has {hardware.CpuName}.";

        var byName = current.Settings.ToLookup(s => Normal(s.Name));
        var entries = new List<PresetEntryCheck>();
        foreach (var entry in preset.Settings)
        {
            if (preset.PreserveOverclocks && BiosRisks.IsOverclock(entry.Name))
            {
                entries.Add(new PresetEntryCheck { Entry = entry, Status = PresetEntryStatus.NotEditable, Detail = "Overclocking setting: this preset leaves it as it is" });
                continue;
            }
            var matches = byName[Normal(entry.Name)].ToList();
            if (matches.Count == 0)
            {
                entries.Add(new PresetEntryCheck { Entry = entry, Status = PresetEntryStatus.NotFound, Detail = "Not in this BIOS" });
                continue;
            }
            var changes = new List<BiosChange>();
            var notOffered = new List<string>();
            var notEditable = 0;
            foreach (var s in matches)
            {
                if (s.Kind == NvramKind.Raw) { notEditable++; continue; }
                if (s.Kind == NvramKind.Options && s.FindOption(entry.Value) == null)
                {
                    notOffered.Add(string.Join(", ", s.Options.Select(o => o.Label)));
                    continue;
                }
                if (s.Kind == NvramKind.Number && !NvramScript.ValidNumber(s, entry.Value, out _))
                {
                    notOffered.Add("a number up to " + s.MaxNumber);
                    continue;
                }
                if (BiosChange.For(s, entry.Value, "Preset: " + preset.Title) is { } c)
                {
                    // Presets never switch security features off by default: such changes start unticked in the review,
                    // judged by the setting's name and by the section the preset's author put it in.
                    // Overclocking settings (clocks, voltages, power limits, memory timings and training) in an imported or
                    // custom preset start unticked too: a wrong value can stop the PC from booting. Bundled presets were
                    // reviewed setting by setting, and the match is broad on purpose, so it isn't applied to them.
                    var reason = BiosRisks.IsSecurity(c.Name) || entry.Section?.Contains("security", StringComparison.OrdinalIgnoreCase) == true ? SecurityOptIn
                        : !preset.Bundled && BiosRisks.IsOverclock(c.Name) ? OverclockOptIn
                        : entry.OptIn ? PresetOptIn
                        : null;
                    if (reason != null) { c.Include = false; c.OptIn = true; c.OptInReason = reason; }
                    changes.Add(c);
                }
            }
            var usable = matches.Count - notOffered.Count - notEditable;
            entries.Add(new PresetEntryCheck
            {
                Entry = entry,
                Changes = changes,
                Status = usable == 0
                    ? notOffered.Count > 0 ? PresetEntryStatus.ValueNotOffered : PresetEntryStatus.NotEditable
                    : changes.Count > 0 ? PresetEntryStatus.WillChange : PresetEntryStatus.AlreadySet,
                Detail = usable == 0
                    ? notOffered.Count > 0 ? $"'{entry.Value}' isn't offered here. Options: {notOffered[0]}" : "Its value can't be edited"
                    : changes.Count > 0
                        ? $"{changes[0].From} → {changes[0].To}" + (matches.Count > 1 ? $" ({changes.Count} of {matches.Count} copies)" : "")
                        : "Already set",
            });
        }

        var usableEntries = entries.Count(e => e.Status is PresetEntryStatus.WillChange or PresetEntryStatus.AlreadySet);
        if (blocker == null && usableEntries == 0)
            blocker = "None of this preset's settings exist on this BIOS with the values it needs.";
        var fit = blocker != null ? PresetFit.Incompatible : usableEntries == entries.Count ? PresetFit.Compatible : PresetFit.Partial;
        var changeCount = entries.Sum(e => e.Changes.Count);
        return new PresetCheck
        {
            Fit = fit, Blocker = blocker, Entries = entries,
            Summary = blocker ?? $"{usableEntries} of {entries.Count} settings found · {changeCount} change{(changeCount == 1 ? "" : "s")} needed",
        };
    }

    public const string SecurityOptIn = "Left out by default because it weakens a security protection (e.g. TPM off can trigger BitLocker recovery). Tick it only if you mean to.";
    public const string OverclockOptIn = "Left out by default because it's a clock, voltage, power-limit or memory-timing setting. A value that doesn't suit this hardware can stop the PC from booting. Tick it only if you know it does.";
    public const string PresetOptIn = "Left out by default: the preset marks it as only for some PCs. Read its note, and tick it if it applies to yours.";

    internal static string Normal(string name) => NvramScript.CleanName(name).ToLowerInvariant();

    private static string Safe(string s) => string.Concat(s.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}
