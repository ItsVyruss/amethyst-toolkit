using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Amethyst.Core.Gpu;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

/// <summary>
/// "Eligible": may be part of a change you confirm once. "Review": has to be picked and confirmed on its own, because it
/// decides whether Windows starts, belongs to security, or is overclocking.
/// </summary>
public enum BiosPolicy { Eligible, Review }

/// <summary>One setting whose good value is documented. See definitions/bios/known-values.json.</summary>
public sealed class KnownBiosSetting
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    /// <summary>One of <see cref="BiosProfiles.Categories"/>.</summary>
    public string Category { get; set; } = "";
    public BiosRelevance Relevance { get; set; } = BiosRelevance.None;
    /// <summary>What boards call it, in lower case. The whole name has to match.</summary>
    public List<string> Names { get; set; } = [];
    /// <summary>"AMD", "Intel" or empty for both.</summary>
    public string Cpu { get; set; } = "";
    /// <summary>Patterns for the board maker and model and the BIOS version; empty for any.</summary>
    public string Board { get; set; } = "";
    public string BiosVersions { get; set; } = "";
    /// <summary>Option labels that are right, best first. Empty when only you can tell (it depends on your parts).</summary>
    public List<string> Values { get; set; } = [];
    public BiosPolicy Policy { get; set; } = BiosPolicy.Review;
    public string Why { get; set; } = "";
    public string Benefit { get; set; } = "";
    public string Downside { get; set; } = "";
    public string Confidence { get; set; } = "";
    public bool Reversible { get; set; } = true;
    public bool RebootRequired { get; set; } = true;
    public string Source { get; set; } = "";
    public bool Security { get; set; }
    /// <summary>"gpu": a graphics card of its own; "uefi": Windows was started in UEFI mode.</summary>
    public List<string> Needs { get; set; } = [];
    /// <summary>Ids of settings that must be right first, and of ones that must not be on.</summary>
    public List<string> Requires { get; set; } = [];
    public List<string> ConflictsWith { get; set; } = [];
    /// <summary>Raises the risk Amethyst works out from the name. It can't lower it.</summary>
    public BiosRisk? Risk { get; set; }
    /// <summary>Where the setting is in one particular BIOS build. Only used when the export comes from that build.</summary>
    public List<BiosToken> Tokens { get; set; } = [];
    /// <summary>The board's default, where it is reliably known. SCEWIN's own "BIOS Default" goes first.</summary>
    public string Default { get; set; } = "";

    /// <summary>The profile this rule came from.</summary>
    [JsonIgnore] public BiosProfile? Profile { get; set; }
}

/// <summary>What changing a setting is good for. Said plainly, so nothing is sold as faster that isn't.</summary>
public enum BiosRelevance { None, Performance, Compatibility, Security, Convenience }

/// <summary>A setting's place in the build of a BIOS whose setup has this checksum.</summary>
public sealed class BiosToken
{
    public string HiiCrc32 { get; set; } = "";
    public string Token { get; set; } = "";
    public string Offset { get; set; } = "";
}

public enum BiosState { AlreadyOptimized, OptimizationAvailable, Default, UserCustomized, Unsupported, Unknown, PotentiallyConflicting }

public sealed record BiosFinding
{
    public required string Title { get; init; }
    public BiosState State { get; init; }
    public string Current { get; init; } = "";
    public string Recommended { get; init; } = "";
    /// <summary>What was found, or why there is nothing to say.</summary>
    public string Detail { get; init; } = "";
    public KnownBiosSetting? Known { get; init; }
    [JsonIgnore] public NvramSetting? Setting { get; init; }
    /// <summary>The change that would make it so; null when there is none to make.</summary>
    public BiosChange? Change { get; init; }
    /// <summary>May be offered ticked. Everything else has to be chosen and confirmed on its own.</summary>
    public bool Safe { get; init; }
}

public sealed class BiosReview
{
    /// <summary>One per entry of the known-value list that fits this processor.</summary>
    public List<BiosFinding> Findings { get; init; } = [];
    /// <summary>Everything else the firmware lists: only whether it is at its default. Amethyst has no opinion on these.</summary>
    public int Settings { get; init; }
    public int AtDefault { get; init; }
    public List<string> Customized { get; init; } = [];
    public int Unknown { get; init; }
}

/// <summary>What the check needs to know about the PC besides the firmware's settings.</summary>
public sealed record BiosContext(BiosHardware Hardware, bool DedicatedGpu, bool? Uefi)
{
    public static BiosContext Current() => new(BiosHardware.Current,
        GpuDetection.Adapters().Any(g => g.Vendor == GpuVendor.Nvidia || g.Name.Contains("Radeon RX", StringComparison.OrdinalIgnoreCase) || g.Name.Contains("Arc", StringComparison.Ordinal)), StartedInUefi());

    /// <summary>1 = legacy BIOS, 2 = UEFI. Null when Windows doesn't say.</summary>
    private static bool? StartedInUefi() => GetFirmwareType(out var t) ? t switch { 1 => false, 2 => true, _ => null } : null;

    [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool GetFirmwareType(out int type);
}

/// <summary>
/// Compares the firmware's settings with a short list of documented values. It never makes up a value: what it proposes is an
/// option the firmware itself lists, and it only proposes one for a setting on the list.
/// </summary>
public static class BiosKnowledge
{
    private sealed class Document { public List<KnownBiosSetting> Settings { get; set; } = []; }

    private static List<KnownBiosSetting>? _all;

    public static IReadOnlyList<KnownBiosSetting> All => _all ??= Load();

    private static List<KnownBiosSetting> Load()
    {
        var assembly = typeof(BiosKnowledge).Assembly;
        // The folder separator in a resource name is the one of the PC it was built on.
        using var s = assembly.GetManifestResourceNames().FirstOrDefault(n => n.EndsWith("known-values.json", StringComparison.Ordinal)) is { } name ? assembly.GetManifestResourceStream(name)! : throw new InvalidOperationException("The list of known BIOS values is missing.");
        return JsonSerializer.Deserialize<Document>(s, Json.Options)!.Settings;
    }

    /// <summary>Settings that are only ever changed one at a time, whatever the list says.</summary>
    public static bool NeedsOwnConfirmation(string name) => BiosRisks.IsSecurity(name) || BiosRisks.IsOverclock(name) || Regex.IsMatch(name, @"\bcsm\b|boot mode|sata mode|raid", RegexOptions.IgnoreCase);

    public static BiosReview Review(NvramScript script, BiosContext pc, IReadOnlyList<KnownBiosSetting>? known = null)
    {
        known ??= All;
        var byName = script.Settings.GroupBy(s => NvramScript.CleanName(s.Name).ToLowerInvariant()).ToDictionary(g => g.Key, g => g.ToList());
        List<NvramSetting> Find(KnownBiosSetting k)
        {
            // The same token means something else in another BIOS, so the checksum and the name both have to fit.
            foreach (var t in k.Tokens.Where(t => script.HiiCrc32 != null && t.HiiCrc32.Equals(script.HiiCrc32, StringComparison.OrdinalIgnoreCase)))
                if (script.Settings.Where(s => s.Key.Equals($"{t.Token}/{t.Offset}", StringComparison.OrdinalIgnoreCase) && k.Names.Contains(NvramScript.CleanName(s.Name).ToLowerInvariant())).ToList() is { Count: > 0 } exact) return exact;
            return k.Names.Select(n => byName.GetValueOrDefault(n)).FirstOrDefault(l => l != null) ?? [];
        }
        bool? Good(KnownBiosSetting k)
        {
            var copies = Find(k);
            return copies.Count == 0 || k.Values.Count == 0 || copies.Any(c => c.Kind != NvramKind.Options || c.Selected < 0) ? null : copies.All(c => IsOneOf(c.CurrentLabel, k.Values));
        }

        var findings = new List<BiosFinding>();
        foreach (var k in known)
        {
            if (k.Cpu.Length > 0 && pc.Hardware.CpuVendor.Length > 0 && !k.Cpu.Equals(pc.Hardware.CpuVendor, StringComparison.OrdinalIgnoreCase)) continue;
            BiosFinding Say(BiosState state, string detail, NvramSetting? s = null) => new() { Title = k.Title, Known = k, State = state, Detail = detail, Setting = s, Current = s?.CurrentLabel ?? "", Recommended = k.Values.FirstOrDefault() ?? "" };
            var copies = Find(k);
            if (copies.Count == 0) { findings.Add(Say(BiosState.Unsupported, "This board's BIOS doesn't list the setting, or gives it another name.")); continue; }
            var setting = copies[0];
            if ((k.Board.Length > 0 && !Regex.IsMatch(pc.Hardware.Board, k.Board, RegexOptions.IgnoreCase)) || (k.BiosVersions.Length > 0 && !Regex.IsMatch(pc.Hardware.BiosVersion, k.BiosVersions, RegexOptions.IgnoreCase)))
            {
                findings.Add(Say(BiosState.Unsupported, "The documented value is for another board or BIOS version.", setting));
                continue;
            }
            if (k.Needs.Contains("gpu") && !pc.DedicatedGpu) { findings.Add(Say(BiosState.Unsupported, "Only matters with a graphics card of its own.", setting)); continue; }
            if (setting.Kind != NvramKind.Options || setting.Selected < 0) { findings.Add(Say(BiosState.Unknown, "The BIOS doesn't say which option is selected.", setting)); continue; }
            if (copies.Select(c => c.CurrentLabel).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1)
            {
                findings.Add(Say(BiosState.PotentiallyConflicting, $"The BIOS lists it {copies.Count} times with different values: {string.Join(", ", copies.Select(c => c.CurrentLabel).Distinct())}. Check it in the BIOS itself.", setting));
                continue;
            }
            if (k.Values.Count == 0) { findings.Add(Say(setting.IsDefault == false ? BiosState.UserCustomized : setting.IsDefault == true ? BiosState.Default : BiosState.Unknown, "The right choice depends on your parts, so Amethyst doesn't suggest one.", setting)); continue; }

            if (IsOneOf(setting.CurrentLabel, k.Values))
            {
                var missing = known.Where(o => k.Requires.Contains(o.Id) && Good(o) == false).Concat(known.Where(o => k.ConflictsWith.Contains(o.Id) && Good(o) == false)).Select(o => o.Title).ToList();
                findings.Add(missing.Count == 0 ? Say(BiosState.AlreadyOptimized, "", setting)
                    : Say(BiosState.PotentiallyConflicting, $"It is on, but can't work until {string.Join(" and ", missing)} {(missing.Count == 1 ? "is" : "are")} set right.", setting));
                continue;
            }
            // Only an option the firmware itself lists is ever proposed.
            var option = k.Values.Select(v => setting.Options.FirstOrDefault(o => o.Label.Equals(v, StringComparison.OrdinalIgnoreCase))).FirstOrDefault(o => o != null);
            if (option == null) { findings.Add(Say(BiosState.Unknown, "The BIOS doesn't offer the documented value under a name Amethyst knows.", setting)); continue; }
            if (k.Needs.Contains("uefi") && pc.Uefi != true)
            {
                findings.Add(Say(BiosState.PotentiallyConflicting, pc.Uefi == false ? "Windows was installed in Legacy mode and wouldn't start after this change." : "Amethyst can't tell whether Windows would still start after this change.", setting));
                continue;
            }
            var change = BiosChange.For(setting, "[" + option.Code + "]", "Auto-check");
            var custom = setting.IsDefault == false;
            findings.Add(Say(custom ? BiosState.UserCustomized : BiosState.OptimizationAvailable,
                custom ? "Somebody changed this from the board's default. If that was you, on purpose, leave it."
                    : setting.IsDefault == null ? "The documented value is different. SCEWIN doesn't say what the board's default is, so make sure you didn't set this yourself." : "The documented value is different.", setting) with
            {
                Recommended = option.Label, Change = change,
                Safe = setting.IsDefault == true && change != null && k.Policy == BiosPolicy.Eligible && !k.Security && !NeedsOwnConfirmation(setting.Name),
            });
        }

        var listed = findings.Where(f => f.Setting != null).SelectMany(f => Find(f.Known!)).ToHashSet();
        var others = script.Settings.Where(s => !listed.Contains(s) && s.Name.Length > 0).ToList();
        return new BiosReview
        {
            Findings = findings, Settings = script.Settings.Count, AtDefault = others.Count(s => s.IsDefault == true), Unknown = others.Count(s => s.IsDefault == null),
            Customized = others.Where(s => s.IsDefault == false).Select(s => $"{s.Name}: {s.CurrentLabel}").Distinct().ToList(),
        };
    }

    private static bool IsOneOf(string label, List<string> values) => values.Any(v => v.Equals(label.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string Label(BiosState s) => s switch
    {
        BiosState.AlreadyOptimized => "Already optimized", BiosState.OptimizationAvailable => "Optimization available", BiosState.Default => "Default", BiosState.UserCustomized => "User customized",
        BiosState.Unsupported => "Unsupported", BiosState.Unknown => "Unknown", _ => "Potentially conflicting",
    };
}
