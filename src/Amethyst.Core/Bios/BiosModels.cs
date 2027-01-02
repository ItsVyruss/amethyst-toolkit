using System.Text.RegularExpressions;

namespace Amethyst.Core.Bios;

public enum BiosRisk { Low, Caution, High }

/// <summary>One setting to change, as shown in the preview and sent to the elevated worker.</summary>
public sealed class BiosChange
{
    public string Key { get; set; } = "";
    public string Name { get; set; } = "";
    public string From { get; set; } = "";
    /// <summary>The value it was reviewed with: an option's code or a number's digits. The write stops if the BIOS has another by then.</summary>
    public string? FromCode { get; set; }
    /// <summary>Option label, or the number for numeric settings.</summary>
    public string To { get; set; } = "";
    /// <summary>Option code (the hex in brackets) for option settings.</summary>
    public string? ToCode { get; set; }
    public string Source { get; set; } = "";
    public BiosRisk Risk { get; set; }
    public string? RiskReason { get; set; }
    public bool Include { get; set; } = true;
    /// <summary>A preset change that starts unticked until you choose it (see <see cref="OptInReason"/>).</summary>
    public bool OptIn { get; set; }
    /// <summary>Why an <see cref="OptIn"/> change was left out by default, shown in the review.</summary>
    public string? OptInReason { get; set; }

    public string Describe() => $"{Name}: {From} → {To}";

    /// <summary>Builds a change for a setting, or null when it already has that value.</summary>
    public static BiosChange? For(NvramSetting s, string labelOrNumber, string source)
    {
        BiosChange change;
        if (s.Kind == NvramKind.Options)
        {
            var option = s.FindOption(labelOrNumber) ?? throw new ArgumentException($"{s.Name} has no option '{labelOrNumber}'.");
            if (s.CurrentCode != null && NvramSetting.SameCode(s.CurrentCode, option.Code)) return null;
            change = new BiosChange { To = option.Label, ToCode = option.Code };
        }
        else if (s.Kind == NvramKind.Number)
        {
            if (!NvramScript.ValidNumber(s, labelOrNumber, out var error)) throw new ArgumentException(error);
            NvramSetting.TryNumber(labelOrNumber, out var parsed);
            var n = parsed.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (n == s.Value) return null;
            change = new BiosChange { To = n };
        }
        else throw new InvalidOperationException($"{s.Name} can't be edited here (its value format isn't a list or a number).");
        change.Key = s.Key;
        change.Name = s.Name;
        change.From = s.CurrentLabel;
        change.FromCode = s.Kind == NvramKind.Options ? s.CurrentCode : s.Value;
        change.Source = source;
        (change.Risk, change.RiskReason) = BiosRisks.Classify(s, change);
        return change;
    }
}

/// <summary>
/// Flags changes that can stop a PC from booting, weaken security, or shift power and heat. It's a name-based
/// guide, not a guarantee: any BIOS change can misbehave on some boards, which is why a backup comes first.
/// </summary>
public static class BiosRisks
{
    private static readonly (Regex Pattern, BiosRisk Risk, string Reason)[] Rules =
    [
        (R(@"secure ?boot|\btpm\b|ftpm|\btsme\b|\bsme\b|\bsnp\b|\bsvm\b|vt-?d|vt-?x|virtuali[sz]ation|iommu|dma protection|variable protection|password|bitlocker|\bsev\b|memory encryption|platform security|\bpsp\b|\bptt\b|\bpluton\b|\bsmee\b|dma mitigation|\bsgx\b|guard extensions|execute disable|\bme state\b|\baes\b|aes-?ni|anti-?theft|security device|trusted execution|\btxt\b|platform trust|rh prevention|row ?hammer|data scrambl|memory scrambl"),
            BiosRisk.High, "Security feature: turning it off weakens protections such as Secure Boot, memory encryption or virtualization-based security."),
        (R(@"volt|\bvdd|vcore|vsoc|vddio|vddp|vddg|\bllc\b|load ?line|offset voltage"), BiosRisk.High, "Voltage: wrong values can damage hardware or stop the PC from booting."),
        (R(@"bclk|base clock|frequency|\bfreq\b|ratio|multiplier|target speed|fclk|uclk|mclk|\bexpo\b|\bxmp\b|\bdocp\b|overclock|precision boost overdrive|curve optimizer|\bppt\b|\btdc\b|\bedc\b|power limit|\bpl[12]\b"), BiosRisk.High, "Clocks and limits: can make the PC unstable or fail to boot until the BIOS resets."),
        (R(@"\bdram\b.*(odt|drive|impedance|timing)|\btcl\b|\btrcd\b|\btrp\b|\btras\b|\btrfc|\bodt\b|drive strength|rtt_|memory timing"), BiosRisk.High, "Memory signal or timing setting: wrong values can stop memory training, so the PC won't boot."),
        (R(@"\bcsm\b|boot mode|legacy|uefi only|storage boot|sata mode|nvme raid|raid mode|lanes configuration|bifurcation"), BiosRisk.High, "Boot or storage mode: Windows may not find its drive until it's changed back."),
        (R(@"c-?state|cstate|\bc6\b|power down|aspm|l1 ?ss|clkreq|spread spectrum|\bd3|power gating|clock gating|idle control|\bsmt\b|hyper-?thread|core count|interleav|apic|\bari\b|above 4g|re-?size bar|\bbar support|fan|integrated graphics|igpu|azalia|hd audio|usb|thunderbolt|memory context restore|fast boot|pause delay|speculative"),
            BiosRisk.Caution, "Changes power, heat, devices or boot behaviour. Usually safe, but check the result after restarting."),
    ];

    private static Regex R(string pattern) => new(pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Judged on the name only: help texts mention clocks and voltages in passing far too often.</summary>
    public static (BiosRisk, string?) Classify(NvramSetting s, BiosChange change) => Classify(s.Name, s.Kind == NvramKind.Number);

    public static (BiosRisk, string?) Classify(string name, bool numeric)
    {
        foreach (var (pattern, risk, reason) in Rules)
            if (pattern.IsMatch(name)) return (risk, reason);
        if (numeric) return (BiosRisk.High, "Numeric value: the BIOS doesn't publish valid ranges, so a wrong number may not boot.");
        return (BiosRisk.Low, null);
    }

    public static bool IsSecurity(string name) => Rules[0].Pattern.IsMatch(name);

    /// <summary>
    /// Overclocking and memory-training settings that a preset with PreserveOverclocks must never touch: CPU and
    /// memory clocks, ratios and voltages, PBO and Curve Optimizer, power limits, EXPO/XMP, memory timings, and the
    /// settings that decide how memory is trained (context restore, power down, gear down). Broad on purpose.
    /// </summary>
    private static readonly Regex Overclock = R(
        @"volt|\bvdd|vcore|vsoc|\bvdimm|\bllc\b|load ?line|bclk|base clock|frequency|\bfreq\b|ratio|multiplier|fclk|uclk|mclk|" +
        @"\bexpo\b|\bxmp\b|x\.m\.p|extreme memory profile|\bdocp\b|overclock|\bpbo\b|precision boost|boost override|curve optimizer|\bscalar\b|\bppt\b|\btdc\b|\bedc\b|" +
        @"power limit|\bpl[12]\b|thermal limit|core performance boost|\bdram\b|memory clock|memory speed|\btcl\b|\btrcd\b|\btrp\b|\btras\b|" +
        @"\btrfc|\bodt\b|drive strength|rtt_|timing|memory context restore|power down enable|gear ?down|\bgdm\b|apbdis|p-?state|" +
        @"spread spectrum|\bsmu\b.*(limit|clock)");

    public static bool IsOverclock(string name) => Overclock.IsMatch(name);
}

/// <summary>The board, firmware and CPU, used for compatibility checks.</summary>
public sealed class BiosHardware
{
    public string BoardMaker { get; init; } = "";
    public string BoardModel { get; init; } = "";
    public string BiosVendor { get; init; } = "";
    public string BiosVersion { get; init; } = "";
    public string BiosDate { get; init; } = "";
    public string CpuName { get; init; } = "";
    /// <summary>"AMD", "Intel" or the raw manufacturer.</summary>
    public string CpuVendor { get; init; } = "";

    public string Board => $"{BoardMaker} {BoardModel}".Trim();

    /// <summary>SCEWIN only works on AMI Aptio firmware.</summary>
    public bool IsAmi => BiosVendor.Contains("American Megatrends", StringComparison.OrdinalIgnoreCase)
                         || Regex.IsMatch(BiosVendor, @"\bAMI\b", RegexOptions.IgnoreCase);

    private static BiosHardware? _current;

    public static BiosHardware Current => _current ??= Detect();

    /// <summary>From the SMBIOS and CPUID strings Windows copies into the registry at boot (no WMI).</summary>
    private static BiosHardware Detect()
    {
        var vendor = SystemInfo.Hardware.CpuVendorId;
        return new BiosHardware
        {
            BoardMaker = SystemInfo.Hardware.Bios("BaseBoardManufacturer"),
            BoardModel = SystemInfo.Hardware.Bios("BaseBoardProduct"),
            BiosVendor = SystemInfo.Hardware.Bios("BIOSVendor"),
            BiosVersion = SystemInfo.Hardware.Bios("BIOSVersion"),
            BiosDate = IsoDate(SystemInfo.Hardware.Bios("BIOSReleaseDate")),
            CpuName = SystemInfo.Hardware.CpuName,
            CpuVendor = VendorName(vendor),
        };
    }

    /// <summary>CPUID vendor strings: "AuthenticAMD" and "GenuineIntel".</summary>
    internal static string VendorName(string vendorId) =>
        vendorId.Contains("AMD", StringComparison.OrdinalIgnoreCase) ? "AMD"
        : vendorId.Contains("Intel", StringComparison.OrdinalIgnoreCase) ? "Intel" : vendorId;

    /// <summary>The registry keeps the BIOS date as MM/DD/YYYY; shown as YYYY-MM-DD.</summary>
    internal static string IsoDate(string date)
    {
        var parts = date.Split('/');
        return parts.Length == 3 && parts[2].Length == 4 && parts[0].Length <= 2 && parts[1].Length <= 2
            ? $"{parts[2]}-{parts[0].PadLeft(2, '0')}-{parts[1].PadLeft(2, '0')}"
            : date;
    }
}
