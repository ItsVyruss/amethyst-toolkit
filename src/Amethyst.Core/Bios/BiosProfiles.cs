using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

/// <summary>How closely a profile fits, closest first. A looser one never replaces what a closer one says.</summary>
public enum BiosTier { BoardAndBios = 1, BoardAndRange, BoardAndFamily, Chipset, Platform, General }

/// <summary>Verified: tried on that board, with a record. Documented: taken from a maker's documentation. Unverified: neither.</summary>
public enum BiosVerification { Unverified, Documented, Verified }

public enum BiosProfileOrigin { BuiltIn, Official, Community }

public sealed class BiosProfileMatch
{
    public string Cpu { get; set; } = "";
    public List<string> Makers { get; set; } = [];
    /// <summary>Exact models. Spaces, dashes and case don't matter; every letter and digit does.</summary>
    public List<string> Models { get; set; } = [];
    public List<string> BoardCodes { get; set; } = [];
    /// <summary>Limits a board profile to these revisions. Empty for any.</summary>
    public List<string> Revisions { get; set; } = [];
    public List<string> Chipsets { get; set; } = [];
    public List<string> Platforms { get; set; } = [];
    public List<string> Bios { get; set; } = [];
    public string BiosFrom { get; set; } = "";
    public string BiosTo { get; set; } = "";
    /// <summary>What the versions of one firmware line start with, e.g. "3." or "F".</summary>
    public List<string> BiosFamilies { get; set; } = [];

    [JsonIgnore] public bool IsBoard => Models.Count > 0 || BoardCodes.Count > 0;
}

/// <summary>One board a profile was tried on.</summary>
public sealed class BiosProfileTest
{
    public string Board { get; set; } = "";
    public string Bios { get; set; } = "";
    public string Cpu { get; set; } = "";
    public string Date { get; set; } = "";
    /// <summary>What was checked, e.g. "written, read back and kept after a restart".</summary>
    public string Result { get; set; } = "";
}

public sealed class BiosProfile
{
    public int Schema { get; set; } = 1;
    public string Id { get; set; } = "";
    public int Version { get; set; } = 1;
    public string Title { get; set; } = "";
    public string Author { get; set; } = "";
    public string Updated { get; set; } = "";
    public BiosVerification Verification { get; set; }
    public BiosProfileMatch Match { get; set; } = new();
    public List<KnownBiosSetting> Settings { get; set; } = [];
    public List<BiosProfileTest> Tests { get; set; } = [];
    public List<string> Changes { get; set; } = [];

    [JsonIgnore] public BiosProfileOrigin Origin { get; set; }
    [JsonIgnore] public bool Trusted => Origin != BiosProfileOrigin.Community;
}

/// <summary>A signed set of profiles, as Amethyst publishes it.</summary>
public sealed class BiosProfilePackage
{
    public int Schema { get; set; } = 1;
    /// <summary>Goes up with every package. An older one is refused, so a withdrawn profile can't be brought back.</summary>
    public int Sequence { get; set; }
    public string Published { get; set; } = "";
    public List<BiosProfile> Profiles { get; set; } = [];
    public List<BiosRevocation> Revoked { get; set; } = [];
    public List<string> Changes { get; set; } = [];
}

public sealed class BiosRevocation
{
    public string Id { get; set; } = "";
    /// <summary>This version and older ones. 0 for all.</summary>
    public int UpTo { get; set; }
    public string Reason { get; set; } = "";
}

public sealed record BiosProfileMatched(BiosProfile Profile, BiosTier Tier);

/// <summary>How well this board is covered, in the words the page shows.</summary>
public sealed record BiosCoverage(string Level, string Detail, string State);

/// <summary>Reads, checks and matches profiles. A profile is data: names, option labels and explanations. Nothing in it is run.</summary>
public static class BiosProfiles
{
    public static readonly string[] Categories = ["CPU", "Memory", "PCIe and GPU", "Boot and system", "Virtualization", "Power management", "Security"];

    public const int MaxBytes = 4 << 20, MaxProfiles = 2000;

    private static readonly JsonSerializerOptions Strict = new(Json.Options) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, MaxDepth = 12, ReadCommentHandling = JsonCommentHandling.Disallow, AllowTrailingCommas = false };

    // ---------- Built in ----------

    private static readonly Lazy<IReadOnlyList<BiosProfile>> Shipped = new(() =>
    {
        var assembly = typeof(BiosProfiles).Assembly;
        var list = new List<BiosProfile>
        {
            new() { Id = GeneralId, Title = "General rules", Author = "Amethyst", Verification = BiosVerification.Documented, Settings = [.. BiosKnowledge.All] },
        };
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.Replace('\\', '/').Contains("bios/profiles/", StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var s = assembly.GetManifestResourceStream(name)!;
            using var m = new MemoryStream();
            s.CopyTo(m);
            list.Add(Parse(m.ToArray()));
        }
        foreach (var p in list) Own(p);
        return list;
    });

    public const string GeneralId = "amethyst.general";

    public static IReadOnlyList<BiosProfile> BuiltIn => Shipped.Value;

    private static BiosProfile Own(BiosProfile p, BiosProfileOrigin origin = BiosProfileOrigin.BuiltIn)
    {
        p.Origin = origin;
        foreach (var s in p.Settings) s.Profile = p;
        return p;
    }

    /// <summary>Everything that may be matched: built in, then the official package, then what the user imported. Withdrawn profiles are left out.</summary>
    public static List<BiosProfile> Load()
    {
        var all = BuiltIn.ToList();
        var package = BiosProfileStore.Official();
        if (package != null)
            foreach (var p in package.Profiles)
            {
                // The package carries the current text of a built-in profile too.
                if (all.FirstOrDefault(o => o.Id == p.Id) is { } old) { if (old.Version >= p.Version) continue; all.Remove(old); }
                all.Add(Own(p, BiosProfileOrigin.Official));
            }
        foreach (var p in BiosProfileStore.Community()) if (all.All(o => o.Id != p.Id)) all.Add(Own(p, BiosProfileOrigin.Community));
        return package == null ? all : all.Where(p => p.Id == GeneralId || !IsRevoked(p, package.Revoked)).ToList();
    }

    internal static bool IsRevoked(BiosProfile p, IEnumerable<BiosRevocation> revoked) => revoked.Any(r => r.Id == p.Id && (r.UpTo == 0 || p.Version <= r.UpTo));

    // ---------- Reading and checking ----------

    /// <summary>Reads one profile and checks it. Throws <see cref="InvalidDataException"/> with everything that is wrong.</summary>
    public static BiosProfile Parse(byte[] json)
    {
        var p = Read<BiosProfile>(json, "profile");
        if (Validate(p) is { Count: > 0 } errors) throw new InvalidDataException(string.Join("\n", errors.Take(20)));
        return p;
    }

    internal static T Read<T>(byte[] json, string what) where T : class
    {
        if (json.Length > MaxBytes) throw new InvalidDataException($"The {what} is larger than {MaxBytes >> 20} MB.");
        try { return JsonSerializer.Deserialize<T>(json.AsSpan().StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]) ? json.AsSpan(3) : json, Strict) ?? throw new InvalidDataException($"The {what} is empty."); }
        catch (Exception ex) when (ex is JsonException or NotSupportedException) { throw new InvalidDataException($"This isn't a valid BIOS {what}: {ex.Message}"); }
    }

    /// <summary>Whether a .json file is meant to be a profile, so an import can tell it from a preset.</summary>
    public static bool LooksLikeProfile(string path)
    {
        try
        {
            if (new FileInfo(path).Length > MaxBytes) return false;
            using var d = JsonDocument.Parse(File.ReadAllBytes(path));
            return d.RootElement.ValueKind == JsonValueKind.Object && d.RootElement.TryGetProperty("schema", out _) && d.RootElement.TryGetProperty("match", out _) && d.RootElement.TryGetProperty("settings", out _);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>No profile may recommend a value for these, wherever it comes from: the right one depends on the individual part.</summary>
    private static readonly Regex NeverRecommended = new(@"volt|\bvdd|vcore|vsoc|\bllc\b|load ?line|bclk|base clock|frequency|\bfreq\b|ratio|multiplier|fclk|uclk|mclk|\bexpo\b|\bxmp\b|x\.m\.p|memory profile|\bdocp\b|overclock|\bpbo\b|boost overdrive|curve optimizer|\bscalar\b|"
        + @"\bppt\b|\btdc\b|\bedc\b|power limit|\bpl[12]\b|thermal limit|\btcl\b|\btrcd\b|\btrp\b|\btras\b|\btrfc|\bodt\b|drive strength|rtt_|timing|password|flash|\bme state\b", RegexOptions.IgnoreCase);

    private static readonly Regex Off = new(@"^(disabled?|off|no|none|not installed)$", RegexOptions.IgnoreCase);

    public static List<string> Validate(BiosProfile p)
    {
        var errors = new List<string>();
        void Need(bool ok, string message) { if (!ok) errors.Add(message); }
        static bool Clean(string? s, int max) => s != null && s.Length <= max && !s.Any(c => char.IsControl(c));
        Need(p.Schema == 1, $"Schema {p.Schema} isn't known. A newer Amethyst may be needed.");
        Need(Regex.IsMatch(p.Id ?? "", @"^[a-z0-9][a-z0-9.\-]{2,79}$"), "id: 3 to 80 small letters, digits, dots and dashes.");
        Need(p.Version >= 1, "version: starts at 1.");
        Need(Clean(p.Title, 120) && p.Title.Length > 0, "title: missing, too long or with control characters.");
        Need(Clean(p.Author, 80) && Clean(p.Updated, 20), "author or updated: too long or with control characters.");
        if (p.Match == null || p.Settings == null || p.Tests == null || p.Changes == null) { errors.Add("match, settings, tests and changes can't be null."); return errors; }
        var m = p.Match;
        var lists = new[] { m.Makers, m.Models, m.BoardCodes, m.Revisions, m.Chipsets, m.Platforms, m.Bios, m.BiosFamilies, p.Changes };
        if (lists.Any(l => l == null || l.Count > 500 || l.Any(s => !Clean(s, 500) || s.Length == 0))) { errors.Add("match or changes: an empty, overlong or null entry."); return errors; }

        Need(m.Cpu is "" or "AMD" or "Intel", "match.cpu: AMD, Intel or empty.");
        foreach (var c in m.Chipsets) Need(BoardDetection.Chipsets.Any(k => k.Name == c), $"match.chipsets: {c} isn't a known chipset.");
        foreach (var s in m.Platforms) Need(BoardDetection.Chipsets.Any(k => k.Platform == s), $"match.platforms: {s} isn't a known platform.");
        foreach (var k in m.Makers) Need(BoardDetection.NormalizeMaker(k) == k, $"match.makers: write {k} as {BoardDetection.NormalizeMaker(k)}.");
        var anyBios = m.Bios.Count > 0 || m.BiosFrom.Length > 0 || m.BiosTo.Length > 0 || m.BiosFamilies.Count > 0;
        if (m.IsBoard)
        {
            Need(m.Makers.Count == 1, "match: a profile for a board names exactly one maker.");
            Need(anyBios, "match: a profile for a board says which BIOS versions it is for.");
            Need(m.Models.All(x => BoardDetection.ModelKey(x).Length >= 3), "match.models: too short to mean one board.");
            if (m.BiosFrom.Length > 0 && m.BiosTo.Length > 0 && m.Makers.Count == 1) Need(BiosVersions.Compare(m.Makers[0], m.BiosFrom, m.BiosTo) is <= 0, "match: biosFrom and biosTo can't be compared, or are the wrong way round.");
        }
        else
        {
            Need(!anyBios, "match: BIOS versions only mean something together with a board.");
            Need(m.Chipsets.Count == 0 || m.Makers.Count > 0, "match: a chipset profile names the makers it is for.");
            Need(m.Chipsets.Count > 0 || m.Platforms.Count > 0, "match: name a board, a chipset or a platform.");
            Need(m.Chipsets.Count > 0 || m.Makers.Count == 0, "match: a platform profile is for every maker. Name chipsets too, or leave makers out.");
            Need(p.Verification != BiosVerification.Verified, "verification: only a board can be verified. Use documented.");
        }
        if (p.Verification == BiosVerification.Verified)
            Need(p.Tests.Any(t => t is { } && t.Board?.Length > 0 && t.Bios?.Length > 0 && t.Result?.Length > 0 && DateOnly.TryParseExact(t.Date, "yyyy-MM-dd", out _)), "tests: a verified profile lists at least one test with board, bios, date (yyyy-MM-dd) and result.");
        foreach (var t in p.Tests) Need(t is { } && Clean(t.Board, 120) && Clean(t.Bios, 60) && Clean(t.Cpu, 120) && Clean(t.Date, 20) && Clean(t.Result, 500), "tests: an entry is too long or has control characters.");

        Need(p.Settings.Count is > 0 and <= 400, "settings: 1 to 400 entries.");
        foreach (var s in p.Settings)
        {
            if (s == null) { errors.Add("settings: a null entry."); continue; }
            var at = $"settings, {s.Id}: ";
            if (new[] { s.Names, s.Values, s.Needs, s.Requires, s.ConflictsWith }.Any(l => l == null || l.Count > 40 || l.Any(x => !Clean(x, 160) || x.Trim().Length == 0)) || s.Tokens == null || s.Tokens.Any(t => t == null)) { errors.Add(at + "an empty, overlong or null entry."); continue; }
            Need(Regex.IsMatch(s.Id ?? "", @"^[a-z0-9][a-z0-9\-]{1,59}$"), at + "id: small letters, digits and dashes.");
            Need(Clean(s.Title, 120) && s.Title.Length > 0, at + "title is missing or too long.");
            Need(new[] { s.Why, s.Benefit, s.Downside }.All(t => Clean(t, 1000)) && s.Why.Length > 0 && s.Benefit.Length > 0 && s.Downside.Length > 0, at + "why, benefit and downside are all needed.");
            Need(Categories.Contains(s.Category), at + "category isn't one of " + string.Join(", ", Categories) + ".");
            Need(s.Confidence is "low" or "medium" or "high", at + "confidence: low, medium or high.");
            Need(s.Names.Count > 0 && s.Names.All(n => n == NvramScript.CleanName(n).ToLowerInvariant()), at + "names: what the BIOS calls it, in small letters.");
            Need(Uri.TryCreate(s.Source, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && Clean(s.Source, 400), at + "source: an https address that supports the value.");
            // Patterns run on this PC, so a profile can't bring any.
            Need(string.IsNullOrEmpty(s.Board) && string.IsNullOrEmpty(s.BiosVersions), at + "board and biosVersions aren't allowed here. Use the profile's match.");
            Need(s.Needs.All(n => n is "gpu" or "uefi"), at + "needs: only gpu and uefi are known.");
            Need(s.Cpu is "" or "AMD" or "Intel", at + "cpu: AMD, Intel or empty.");
            Need(Clean(s.Default, 160), at + "default is too long.");
            Need(s.Tokens.Count == 0 || m.IsBoard, at + "tokens belong to one board's BIOS, so only a board profile can have them.");
            foreach (var t in s.Tokens) Need(new[] { t.HiiCrc32, t.Token, t.Offset }.All(h => Regex.IsMatch(h ?? "", @"^[0-9A-Fa-f]{1,8}$")), at + "tokens: hiiCrc32, token and offset in hex, as SCEWIN exports them.");
            if (s.Values.Count == 0) continue;
            Need(s.Values.All(v => !Regex.IsMatch(v, @"^(0x)?[0-9a-f]+$", RegexOptions.IgnoreCase) && !v.StartsWith('[')), at + "values: the option's label, not a number or code.");
            foreach (var n in s.Names.Append(s.Title))
            {
                Need(!NeverRecommended.IsMatch(n), at + $"no profile may recommend a value for \"{n}\": it depends on the individual part.");
                Need(!BiosRisks.IsSecurity(n) || !s.Values.Any(Off.IsMatch), at + $"a profile may not turn off \"{n}\", a security feature.");
                Need(s.Policy == BiosPolicy.Review || !BiosKnowledge.NeedsOwnConfirmation(n), at + $"\"{n}\" has to be policy \"review\".");
            }
        }
        foreach (var g in p.Settings.Where(s => s?.Id != null).GroupBy(s => s.Id).Where(g => g.Count() > 1)) errors.Add($"settings: {g.Key} is listed {g.Count()} times.");
        foreach (var g in p.Settings.Where(s => s?.Names != null).SelectMany(s => s.Names.Distinct()).GroupBy(n => n).Where(g => g.Count() > 1)) errors.Add($"settings: the name \"{g.Key}\" belongs to two entries.");
        foreach (var s in p.Settings.Where(s => s?.Requires != null && s.ConflictsWith != null))
            foreach (var id in s.Requires.Concat(s.ConflictsWith))
                Need(id != s.Id && (p.Settings.Any(o => o?.Id == id) || BiosKnowledge.All.Any(o => o.Id == id)), $"settings, {s.Id}: {id} isn't a setting of this profile or of the general rules.");
        return errors;
    }

    // ---------- Matching ----------

    /// <summary>Null when the profile isn't for this PC.</summary>
    public static BiosTier? Fit(BiosProfile p, BoardIdentity id)
    {
        var m = p.Match;
        if (p.Id == GeneralId) return BiosTier.General;
        if (m.Cpu.Length > 0 && m.Cpu != id.Facts.CpuVendor) return null;
        // With contradicting hardware data nothing more specific than the general rules is picked.
        if (id.Ambiguous) return null;
        if (m.Makers.Count > 0 && !m.Makers.Contains(id.Maker)) return null;
        if (m.Platforms.Count > 0 && !m.Platforms.Contains(id.Platform)) return null;
        if (m.Chipsets.Count > 0 && !m.Chipsets.Contains(id.Chipset)) return null;
        if (!m.IsBoard) return m.Chipsets.Count > 0 ? BiosTier.Chipset : BiosTier.Platform;
        var board = (id.BoardCode.Length > 0 && m.BoardCodes.Contains(id.BoardCode, StringComparer.OrdinalIgnoreCase)) || (id.ModelKey.Length > 0 && m.Models.Any(x => BoardDetection.ModelKey(x) == id.ModelKey));
        if (!board) return null;
        if (m.Revisions.Count > 0 && !m.Revisions.Contains(id.Revision, StringComparer.OrdinalIgnoreCase)) return null;
        var bios = id.Facts.BiosVersion.Trim();
        if (m.Bios.Contains(bios, StringComparer.OrdinalIgnoreCase)) return BiosTier.BoardAndBios;
        if ((m.BiosFrom.Length > 0 || m.BiosTo.Length > 0) && (m.BiosFrom.Length == 0 || BiosVersions.Compare(id.Maker, bios, m.BiosFrom) is >= 0) && (m.BiosTo.Length == 0 || BiosVersions.Compare(id.Maker, bios, m.BiosTo) is <= 0)) return BiosTier.BoardAndRange;
        return bios.Length > 0 && m.BiosFamilies.Any(f => bios.StartsWith(f, StringComparison.OrdinalIgnoreCase)) ? BiosTier.BoardAndFamily : null;
    }

    /// <summary>The profiles for this PC, closest first; trusted ones before community ones of the same closeness.</summary>
    public static List<BiosProfileMatched> Match(IEnumerable<BiosProfile> profiles, BoardIdentity id) =>
        profiles.Select(p => (p, t: Fit(p, id))).Where(x => x.t != null).Select(x => new BiosProfileMatched(x.p, x.t!.Value))
            .OrderBy(x => x.Tier).ThenBy(x => x.Profile.Origin == BiosProfileOrigin.Community).ThenByDescending(x => x.Profile.Verification).ThenBy(x => x.Profile.Id, StringComparer.Ordinal).ToList();

    /// <summary>
    /// The rules of all matching profiles, each setting once, from the closest profile that has it. Community profiles only add
    /// settings no trusted profile covers: an unchecked file can't replace or silence a checked rule.
    /// </summary>
    public static List<KnownBiosSetting> Merge(IReadOnlyList<BiosProfileMatched> matches)
    {
        var rules = new List<KnownBiosSetting>();
        var ids = new HashSet<string>();
        var names = new HashSet<string>();
        foreach (var s in matches.OrderBy(m => m.Profile.Trusted ? 0 : 1).ThenBy(m => m.Tier).SelectMany(m => m.Profile.Settings))
        {
            if (!ids.Add(s.Id) || s.Names.Any(names.Contains)) continue;
            foreach (var n in s.Names) names.Add(n);
            rules.Add(s);
        }
        return rules;
    }

    public static List<BiosCoverage> Coverage(IReadOnlyList<BiosProfileMatched> matches, BoardIdentity id)
    {
        var trusted = matches.Where(m => m.Profile.Trusted).ToList();
        string Names(Func<BiosProfileMatched, bool> which) => string.Join(", ", trusted.Where(which).Select(m => m.Profile.Title));
        var board = trusted.FirstOrDefault(m => m.Tier <= BiosTier.BoardAndFamily);
        var list = new List<BiosCoverage>
        {
            board != null ? new("Exact board profile", $"{board.Profile.Title}, version {board.Profile.Version}. " + (board.Tier switch { BiosTier.BoardAndBios => "For exactly this BIOS version.", BiosTier.BoardAndRange => "For a range of BIOS versions that includes yours.", _ => "For this line of BIOS versions." }),
                    board.Profile.Verification == BiosVerification.Verified ? "Verified" : "Documented")
                : new("Exact board profile", id.Ambiguous ? "Not picked while the board isn't clear." : "Nobody has checked this board and BIOS version yet. Settings that only this board has need your own judgement.", "None"),
            Names(m => m.Tier == BiosTier.Chipset) is { Length: > 0 } chipset ? new("Chipset baseline", chipset + ". A starting point for boards with this chipset, not proof that they all offer the same settings.", "Available") : new("Chipset baseline", id.Chipset.Length > 0 ? $"There is none for {id.Maker} {id.Chipset} boards." : "The chipset isn't known.", "None"),
            Names(m => m.Tier == BiosTier.Platform) is { Length: > 0 } platform ? new("Platform rules", platform, "Available") : new("Platform rules", id.Platform.Length > 0 ? $"There are none for {id.Platform}." : "The platform isn't known.", "None"),
            new("General rules", "Settings whose good value is documented for every board that has them.", "Available"),
        };
        if (matches.Where(m => !m.Profile.Trusted).ToList() is { Count: > 0 } community) list.Add(new("Community profiles", string.Join(", ", community.Select(m => m.Profile.Title)) + ". Imported by you and not checked by Amethyst.", "Unverified"));
        return list;
    }
}
