using System.Buffers.Binary;
using System.Text.Json;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Bios;

public sealed record BiosChipset(string Name, string Platform, IReadOnlyList<string>? Pci = null);

/// <summary>What Windows and the firmware say about the board, before any of it is interpreted. Serial numbers are never read.</summary>
public sealed record BoardFacts
{
    public string Maker { get; init; } = "";
    public string Model { get; init; } = "";
    public string Revision { get; init; } = "";
    public string BiosVendor { get; init; } = "";
    public string BiosVersion { get; init; } = "";
    public string BiosDate { get; init; } = "";
    public string CpuName { get; init; } = "";
    public string CpuVendor { get; init; } = "";
    /// <summary>"AMD64 Family 26 Model 68 Stepping 0".</summary>
    public string CpuIdentifier { get; init; } = "";
    /// <summary>SMBIOS "processor upgrade": the socket, as a code.</summary>
    public int SocketCode { get; init; }
    /// <summary>Device ids of connected Intel PCI devices, e.g. "7A06".</summary>
    public IReadOnlyList<string> IntelPci { get; init; } = [];
    public IReadOnlyList<MemoryModule> Memory { get; init; } = [];
    public int MemorySlots { get; init; }
}

/// <summary>Which board this is, in the one spelling profiles are matched against.</summary>
public sealed record BoardIdentity
{
    public required BoardFacts Facts { get; init; }
    /// <summary>"ASUS", "MSI", … or the maker's own text when it isn't a known one.</summary>
    public string Maker { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>The model without spaces, dashes and case, for comparing. Boards that differ in any letter or digit stay different.</summary>
    public string ModelKey { get; init; } = "";
    /// <summary>The maker's own number for the board, e.g. MSI's "MS-7E12". Empty when it doesn't give one.</summary>
    public string BoardCode { get; init; } = "";
    public string Revision { get; init; } = "";
    public string Chipset { get; init; } = "";
    /// <summary>How the chipset was found out.</summary>
    public string ChipsetSource { get; init; } = "";
    /// <summary>The socket: "AM5", "LGA1700", … Empty when nothing says.</summary>
    public string Platform { get; init; } = "";
    public string CpuArchitecture { get; init; } = "";
    /// <summary>What contradicts itself. While there is any, no board, chipset or platform profile is picked automatically.</summary>
    public IReadOnlyList<string> Ambiguities { get; init; } = [];
    /// <summary>Chipsets to choose from when it is ambiguous.</summary>
    public IReadOnlyList<string> Candidates { get; init; } = [];
    public bool Ambiguous => Ambiguities.Count > 0;

    public string Display => $"{Maker} {Model}".Trim();
    public string MemorySummary => Facts.Memory.Count == 0 ? "" : $"{Facts.Memory.Sum(m => m.Bytes) >> 30} GB, {Facts.Memory.Count} of {Facts.MemorySlots} slots"
        + (Facts.Memory[0].Type.Length > 0 ? ", " + Facts.Memory[0].Type : "") + (Facts.Memory.Min(m => m.SpeedMts) is { } mts ? $" at {mts} MT/s" : "");
}

/// <summary>
/// Works out the board from several sources that have to agree: the SMBIOS table, the chipset's own PCI id (Intel), the
/// socket the firmware reports, and the processor's family and model.
/// </summary>
public static class BoardDetection
{
    private sealed class Document { public List<BiosChipset> Chipsets { get; set; } = []; }

    private static readonly Lazy<IReadOnlyList<BiosChipset>> Table = new(() =>
    {
        using var s = typeof(BoardDetection).Assembly.GetManifestResourceStream(typeof(BoardDetection).Assembly.GetManifestResourceNames().First(n => n.EndsWith("chipsets.json", StringComparison.Ordinal)))!;
        return JsonSerializer.Deserialize<Document>(s, Json.Options)!.Chipsets;
    });

    public static IReadOnlyList<BiosChipset> Chipsets => Table.Value;

    private static readonly (string Maker, string Pattern)[] Makers =
    [
        ("ASUS", @"^asus"), ("ASRock", @"^as\s?rock"), ("MSI", @"^(micro-?star|msi\b)"), ("Gigabyte", @"^(giga-?byte|aorus)"), ("Biostar", @"^biostar"), ("EVGA", @"^evga"),
        ("Supermicro", @"^super\s?micro"), ("NZXT", @"^nzxt"), ("Colorful", @"^colorful"), ("Maxsun", @"^maxsun"), ("Intel", @"^intel"), ("Dell", @"^dell\b"), ("HP", @"^(hp\b|hewlett)"), ("Lenovo", @"^lenovo"), ("Acer", @"^acer"),
    ];

    /// <summary>"ASUSTeK COMPUTER INC." and "ASUS" are the same company; "Micro-Star International Co., Ltd." is MSI.</summary>
    public static string NormalizeMaker(string raw)
    {
        var t = Regex.Replace(raw.Trim(), @"\s+", " ");
        if (IsPlaceholder(t)) return "";
        foreach (var (maker, pattern) in Makers) if (Regex.IsMatch(t, pattern, RegexOptions.IgnoreCase)) return maker;
        return Regex.Replace(t, @",?\s*(co\.?,?\s*ltd\.?|inc\.?|corp(oration)?\.?|limited|gmbh|group|technology)\s*$", "", RegexOptions.IgnoreCase).Trim();
    }

    /// <summary>The model as shown, and the board number MSI puts behind it in brackets.</summary>
    public static (string Model, string Code) NormalizeModel(string raw)
    {
        var t = Regex.Replace(raw.Trim(), @"\s+", " ");
        if (IsPlaceholder(t)) return ("", "");
        var code = Regex.Match(t, @"\(?\b(MS-[0-9A-Z]{4,5})\b\)?", RegexOptions.IgnoreCase);
        if (code.Success) t = t.Remove(code.Index, code.Length).Trim();
        return (Regex.Replace(t, @"\s+", " "), code.Success ? code.Groups[1].Value.ToUpperInvariant() : "");
    }

    /// <summary>Only spelling goes: spaces, dashes, brackets, case. "B650-PLUS" and "B650-PLUS WIFI" are two boards and stay two.</summary>
    public static string ModelKey(string model) => string.Concat(NormalizeModel(model).Model.ToUpperInvariant().Where(c => char.IsLetterOrDigit(c) || c == '+'));

    internal static string NormalizeRevision(string raw)
    {
        var t = Regex.Replace(raw.Trim(), @"^rev(ision)?\.?\s*", "", RegexOptions.IgnoreCase);
        // "x.x", "1.xx" and "Default string" are what makers leave in when they didn't fill it out.
        return IsPlaceholder(t) || t.Contains('x', StringComparison.OrdinalIgnoreCase) ? "" : t;
    }

    private static bool IsPlaceholder(string t) => t.Length == 0 || Regex.IsMatch(t, @"^(default string|to be filled|system (manufacturer|product|version)|not applicable|n/a|none|unknown|o\.e\.m\.|undefined|not specified)", RegexOptions.IgnoreCase);

    /// <summary>SMBIOS socket codes of the desktop platforms (DMTF DSP0134, "processor upgrade").</summary>
    private static string Socket(int code) => code switch { 0x31 => "AM4", 0x49 => "AM5", 0x3E => "LGA1200", 0x40 => "LGA1700", 0x3F => "LGA4677", _ => "" };

    /// <summary>Architecture, and the desktop socket it uses. Empty for a processor not in the list; that is no contradiction.</summary>
    internal static (string Name, string Platform) Architecture(string vendor, string identifier)
    {
        if (Regex.Match(identifier, @"Family (\d+) Model (\d+)", RegexOptions.IgnoreCase) is not { Success: true } m) return ("", "");
        return (vendor, int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) switch
        {
            ("AMD", 23, 1 or 17) => ("Zen", ""), ("AMD", 23, 8 or 24) => ("Zen+", ""), ("AMD", 23, 113) => ("Zen 2", "AM4"), ("AMD", 23, 49 or 96 or 104 or 144 or 160) => ("Zen 2", ""),
            ("AMD", 25, 33) => ("Zen 3", "AM4"), ("AMD", 25, 80) => ("Zen 3", ""), ("AMD", 25, 68) => ("Zen 3+", ""), ("AMD", 25, 97) => ("Zen 4", "AM5"), ("AMD", 25, 24 or 116 or 117 or 120) => ("Zen 4", ""),
            ("AMD", 26, 68) => ("Zen 5", "AM5"), ("AMD", 26, 8 or 36 or 96 or 112) => ("Zen 5", ""),
            ("Intel", 6, 165) => ("Comet Lake", "LGA1200"), ("Intel", 6, 167) => ("Rocket Lake", "LGA1200"), ("Intel", 6, 151) => ("Alder Lake", "LGA1700"), ("Intel", 6, 154) => ("Alder Lake (mobile)", ""),
            ("Intel", 6, 183 or 191) => ("Raptor Lake", "LGA1700"), ("Intel", 6, 186) => ("Raptor Lake (mobile)", ""), ("Intel", 6, 198) => ("Arrow Lake", "LGA1851"),
            _ => ("", ""),
        };
    }

    /// <param name="chosenChipset">The user's answer to an ambiguous detection, or null.</param>
    public static BoardIdentity Identify(BoardFacts f, string? chosenChipset = null)
    {
        var (model, code) = NormalizeModel(f.Model);
        var (architecture, cpuPlatform) = Architecture(f.CpuVendor, f.CpuIdentifier);
        var socket = Socket(f.SocketCode);
        // A socket that isn't a desktop one: the same processor soldered into a laptop.
        if (f.SocketCode > 2 && socket.Length == 0) cpuPlatform = "";
        // The longest name first, so "X670E" isn't read as "X670".
        var pattern = @"(?<![A-Z0-9])(" + string.Join("|", Chipsets.Select(c => c.Name).OrderByDescending(n => n.Length)) + @")(?![0-9])";
        var byName = Regex.Matches(model.ToUpperInvariant(), pattern).Select(m => m.Value).Distinct().ToList();
        var byPci = Chipsets.Where(c => c.Pci?.Any(id => f.IntelPci.Contains(id, StringComparer.OrdinalIgnoreCase)) == true).Select(c => c.Name).ToList();
        var problems = new List<string>();
        var candidates = byPci.Concat(byName).Distinct().ToList();
        string chipset = "", source = "";
        if (chosenChipset != null && candidates.Contains(chosenChipset)) (chipset, source) = (chosenChipset, "chosen by you");
        else if (candidates.Count > 1)
            problems.Add(byPci.Count == 1 && byName.Count == 1 ? $"The board calls itself {byName[0]}, but its chipset identifies itself as {byPci[0]}." : $"The board fits more than one chipset: {string.Join(", ", candidates)}.");
        else if (candidates.Count == 1) (chipset, source) = (candidates[0], byPci.Count == 0 ? "from the board's model name" : byName.Count == 0 ? "from the chipset's own id" : "from the chipset's own id and the model name");

        var chipsetPlatform = Chipsets.FirstOrDefault(c => c.Name == chipset)?.Platform ?? "";
        var said = new[] { ("the chipset", chipsetPlatform), ("the firmware", socket), ("the processor", cpuPlatform) }.Where(p => p.Item2.Length > 0).ToList();
        if (said.Select(p => p.Item2).Distinct().Count() > 1) problems.Add("The platform isn't clear: " + string.Join(", ", said.Select(p => $"{p.Item1} says {p.Item2}")) + ".");
        return new BoardIdentity
        {
            Facts = f, Maker = NormalizeMaker(f.Maker), Model = model, ModelKey = ModelKey(model), BoardCode = code, Revision = NormalizeRevision(f.Revision), Chipset = chipset, ChipsetSource = source,
            Platform = said.Count > 0 && problems.Count == 0 ? said[0].Item2 : "", CpuArchitecture = architecture, Ambiguities = problems, Candidates = candidates,
        };
    }

    private static BoardFacts? _facts;

    /// <summary>This PC. Read once; none of it changes while the app runs.</summary>
    public static BoardIdentity Current() => Identify(_facts ??= Read(), AppSettings.Current.BiosChipsetChoice);

    private static BoardFacts Read()
    {
        var h = BiosHardware.Current;
        var facts = new BoardFacts
        {
            Maker = h.BoardMaker, Model = h.BoardModel, Revision = Hardware.Bios("BaseBoardVersion"), BiosVendor = h.BiosVendor, BiosVersion = h.BiosVersion, BiosDate = h.BiosDate,
            CpuName = h.CpuName, CpuVendor = h.CpuVendor, CpuIdentifier = Hardware.CpuIdentifier,
        };
        try { facts = Merge(facts, MemoryModules.Table()); }
        catch (Exception ex) { Log.Warn("Board detection, SMBIOS: " + ex.Message); }
        try
        {
            var (modules, slots) = MemoryModules.Read();
            facts = facts with { Memory = modules, MemorySlots = slots };
        }
        catch (Exception ex) { Log.Warn("Board detection, memory: " + ex.Message); }
        try
        {
            // Connected devices only: Windows also remembers the chipset of a board that was replaced.
            facts = facts with { IntelPci = DeviceInventory.List().Select(d => Regex.Match(d.InstanceId, @"^PCI\\VEN_8086&DEV_([0-9A-F]{4})", RegexOptions.IgnoreCase)).Where(m => m.Success).Select(m => m.Groups[1].Value.ToUpperInvariant()).Distinct().ToList() };
        }
        catch (Exception ex) { Log.Warn("Board detection, devices: " + ex.Message); }
        return facts;
    }

    /// <summary>Fills in what the registry copy left empty, and the socket, from the SMBIOS table (types 0, 2 and 4).</summary>
    internal static BoardFacts Merge(BoardFacts f, ReadOnlySpan<byte> table)
    {
        static string Or(string a, string b) => a.Length > 0 ? a : b;
        for (var at = 0; MemoryModules.Next(table, ref at, out var type, out var s, out var strings);)
        {
            if (type == 0 && s.Length >= 9)
                f = f with { BiosVendor = Or(f.BiosVendor, MemoryModules.Text(strings, s[4])), BiosVersion = Or(f.BiosVersion, MemoryModules.Text(strings, s[5])), BiosDate = Or(f.BiosDate, BiosHardware.IsoDate(MemoryModules.Text(strings, s[8]))) };
            else if (type == 2 && s.Length >= 7)
                f = f with { Maker = Or(f.Maker, MemoryModules.Text(strings, s[4])), Model = Or(f.Model, MemoryModules.Text(strings, s[5])), Revision = Or(f.Revision, MemoryModules.Text(strings, s[6])) };
            else if (type == 4 && s.Length >= 0x1A && f.SocketCode == 0)
                f = f with { SocketCode = s[0x19] };
        }
        return f;
    }
}

/// <summary>
/// Orders BIOS versions of one maker. Every maker counts differently, and a comparison that isn't certain is no comparison:
/// null means "can't tell", and a profile limited to a range then doesn't match.
/// </summary>
public static class BiosVersions
{
    public static int? Compare(string maker, string a, string b)
    {
        a = a.Trim().ToUpperInvariant(); b = b.Trim().ToUpperInvariant();
        if (a.Length == 0 || b.Length == 0) return null;
        if (a == b) return 0;
        return maker switch
        {
            "ASUS" => Numbers(a, b, @"^(\d{3,5})$"),
            "ASRock" => Numbers(a, b, @"^[PL]?(\d+)\.(\d+)$"),
            "Gigabyte" => Gigabyte(a, b),
            "MSI" => Msi(a, b),
            _ => Regex.IsMatch(a, @"^\d+(\.\d+)*$") && Regex.IsMatch(b, @"^\d+(\.\d+)*$") && a.Count(c => c == '.') == b.Count(c => c == '.') ? Sequence(a.Split('.'), b.Split('.')) : null,
        };
    }

    private static int? Numbers(string a, string b, string pattern)
    {
        var (x, y) = (Regex.Match(a, pattern), Regex.Match(b, pattern));
        // "3.20" and "3.3" would be ambiguous (20 or 2?), so minor versions of different length aren't compared.
        if (!x.Success || !y.Success || (x.Groups.Count > 2 && x.Groups[2].Length != y.Groups[2].Length)) return null;
        return Sequence(x.Groups.Cast<Group>().Skip(1).Select(g => g.Value).ToArray(), y.Groups.Cast<Group>().Skip(1).Select(g => g.Value).ToArray());
    }

    private static int? Sequence(string[] a, string[] b)
    {
        for (var i = 0; i < a.Length; i++)
        {
            if (!long.TryParse(a[i], out var x) || !long.TryParse(b[i], out var y)) return null;
            if (x != y) return x.CompareTo(y);
        }
        return 0;
    }

    /// <summary>"F32" is newer than its betas "F32a" and "F32b". "FA" to "FZ" are a count of their own and aren't compared with numbers.</summary>
    private static int? Gigabyte(string a, string b)
    {
        var (x, y) = (Regex.Match(a, @"^F(\d+)([A-Z])?$"), Regex.Match(b, @"^F(\d+)([A-Z])?$"));
        if (!x.Success || !y.Success) return null;
        var n = int.Parse(x.Groups[1].Value).CompareTo(int.Parse(y.Groups[1].Value));
        if (n != 0) return n;
        var (p, q) = (x.Groups[2].Value, y.Groups[2].Value);
        return p == q ? 0 : p.Length == 0 ? 1 : q.Length == 0 ? -1 : string.CompareOrdinal(p, q);
    }

    /// <summary>"1.E3" follows "1.90": each place counts 0 to 9, then A to Z. A test build ("1.E31") isn't compared.</summary>
    private static int? Msi(string a, string b) =>
        Regex.IsMatch(a, @"^[0-9A-Z]\.[0-9A-Z]{2}$") && Regex.IsMatch(b, @"^[0-9A-Z]\.[0-9A-Z]{2}$") ? Math.Sign(string.CompareOrdinal(a, b)) : null;
}
