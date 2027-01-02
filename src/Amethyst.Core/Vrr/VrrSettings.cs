using System.Globalization;

namespace Amethyst.Core.Vrr;

/// <summary>The parts of the page. Everything whose effect is poorly understood sits under Experimental.</summary>
public enum VrrSection { Lfc, Smoothing, Behavior, Cursor, Experimental }

public enum VrrRisk { Normal, Caution, Experimental }

public enum VrrEditor { Switch, Choice, Number, FrameSplit }

/// <summary>One entry of a list. A null value means "remove the override and let the driver decide".</summary>
public sealed record VrrOption(uint? Value, string Label);

/// <summary>
/// One setting of the NVIDIA display driver, stored as a number in the graphics adapter's driver key. NVIDIA doesn't
/// document any of them. Names, defaults and meanings come from Orbmu2k's analysis of driver 621.12 (docs/GSYNC.md).
/// </summary>
public sealed record VrrSetting(string Id, string ValueName, string Title, string Group, VrrSection Section, VrrRisk Risk, VrrEditor Editor)
{
    /// <summary>What the driver uses when the value isn't there. Null when that depends on the graphics card.</summary>
    public uint? Default { get; init; }
    /// <summary>Shown instead of a default that isn't a fixed number.</summary>
    public string? DefaultNote { get; init; }
    public string Effect { get; init; } = "";
    public string SideEffect { get; init; } = "";
    /// <summary>How sure the analysis is about the effect: high, medium or low.</summary>
    public string Confidence { get; init; } = "";
    /// <summary>The bits this setting owns, when several settings share one value. 0 = the whole value.</summary>
    public uint Mask { get; init; }
    public uint On { get; init; } = 1;
    public IReadOnlyList<VrrOption> Options { get; init; } = [];
    public uint Min { get; init; }
    public uint Max { get; init; } = uint.MaxValue;
    /// <summary>When 0 is allowed as "off" but small numbers above it aren't, the smallest of those that is.</summary>
    public uint MinAboveZero { get; init; }
    public uint Step { get; init; } = 1;
    /// <summary>Stored units per shown unit, for example 1000 for a limit stored in mHz and shown in Hz.</summary>
    public uint Scale { get; init; } = 1;
    public string Unit { get; init; } = "";

    /// <summary>The number the driver works with: the stored one, or its default.</summary>
    public uint? Effective(uint? stored) => stored ?? Default;

    /// <summary>For a switch: whether it is on. Null when the driver decides and the default isn't known.</summary>
    public bool? IsOn(uint? stored) => Effective(stored) is not { } v ? null : Mask != 0 ? (v & Mask) != 0 : v != 0;

    /// <summary>The value to store for a new setting, keeping the bits that belong to others. Null when nothing needs storing.</summary>
    public uint? Compose(uint? stored, uint? part)
    {
        if (Mask == 0) return part == Default ? null : part;
        var all = Effective(stored) ?? 0;
        var value = all & ~Mask | (part ?? Default ?? 0) & Mask;
        return value == Default ? null : value;
    }

    /// <summary>The part of the value that belongs to this setting, to compare two states.</summary>
    public uint? Own(uint? stored) => Mask == 0 ? Effective(stored) : Effective(stored) & Mask;

    public bool IsDefault(uint? stored) => stored == null || Own(stored) == Own(null);

    public string Describe(uint? stored)
    {
        if (Effective(stored) is not { } v) return DefaultNote ?? "Driver default";
        switch (Editor)
        {
            case VrrEditor.FrameSplit: return new FrameSplit(v).Describe();
            case VrrEditor.Switch: return IsOn(stored) == true ? "On" : "Off";
            case VrrEditor.Choice: return Options.FirstOrDefault(o => o.Value == v)?.Label ?? $"Unlisted value ({v})";
            default:
                var number = (v / (double)Scale).ToString("0.###", CultureInfo.InvariantCulture);
                return Min == 0 && MinAboveZero > 0 && v == 0 ? "No limit" : Unit.Length == 0 ? number : Unit is "%" or "‰" ? number + Unit : number + " " + Unit;
        }
    }

    public string DescribeDefault() => DefaultNote ?? Describe(null);

    /// <summary>Why Amethyst won't write this number for this setting, or null when it is fine.</summary>
    internal string? Problem(uint v) => Editor switch
    {
        VrrEditor.FrameSplit => new FrameSplit(v).IsOffered ? null : $"{Title}: 0x{v:X8} is not one of the modes Amethyst offers.",
        VrrEditor.Choice => Options.Any(o => o.Value == v) ? null : $"{Title}: {v} is not one of the listed choices.",
        VrrEditor.Switch => Mask != 0 || v is 0 || v == On ? null : $"{Title}: {v} is neither on nor off.",
        _ => v >= Min && v <= Max && (v == 0 || v >= MinAboveZero) ? null
            : $"{Title}: {(v / (double)Scale).ToString("0.###", CultureInfo.InvariantCulture)} is outside {(Min == 0 && MinAboveZero > 0 ? "0 or " : "")}{Math.Max(Min, MinAboveZero) / (double)Scale:0.###} to {Max / (double)Scale:0.###} {Unit}".TrimEnd() + ".",
    };
}

/// <summary>Every driver value Amethyst may touch. Nothing outside this list is ever written, here or in the elevated worker.</summary>
public static class VrrCatalog
{
    /// <summary>The driver whose settings were analysed. Others may behave differently.</summary>
    public const string AnalysedDriver = "621.12";

    public const string SourceUrl = "https://github.com/Orbmu2k/NvidiaGsyncTweaks";

    public static IReadOnlyList<VrrSetting> All { get; } =
    [
        new("lfc.mode", FrameSplit.ValueName, "When frames are doubled", "Frame doubling", VrrSection.Lfc, VrrRisk.Normal, VrrEditor.FrameSplit)
        {
            Default = FrameSplit.DriverDefault.Raw, Confidence = "high",
            Effect = "Decides at which frame rate the driver starts showing each frame twice. NVIDIA's rule doubles well above the display's minimum on fast displays; the lowest multiplier waits until the frame rate drops below it.",
            SideEffect = "The switch moves to the display's minimum refresh rate, it doesn't go away. Games hovering right at that rate can still flicker or hitch.",
        },
        Number("lfc.decay", "vrrDecayCoefficient", "Frame time tracking", "How quickly it reacts", VrrSection.Lfc, VrrRisk.Normal, 30, 1, 100, 5, "%", "high",
            "How much the newest frame counts in the driver's running estimate of your frame time, which the multiplier is chosen from. Lower is steadier, higher follows changes faster.",
            "Too high and single slow frames flip the multiplier; too low and it lags behind real changes."),
        Number("lfc.hitch", "anomalousFrametimeDetectionCooldown", "Hitch filter pause", "How quickly it reacts", VrrSection.Lfc, VrrRisk.Caution, 10, 1, 1000, 1, "frames", "high",
            "A frame that takes over five times the estimate is ignored once. The filter then stays off for this many frames.",
            "0 isn't offered: the driver would then never follow a lasting drop in frame rate."),
        Choice("lfc.metering", "enableVrrFlipMetering", "Frame generation pacing", "Frame generation", VrrSection.Lfc, VrrRisk.Experimental, 3, "medium",
            "Whether the driver spaces out frames that arrive with a frame count, using the same multiplier. This is most likely how generated frames are paced.",
            "Turning it off can make frame generation uneven.",
            new(3, "On"), new(1, "Only frames that carry a count"), new(0, "Off")),

        Choice("smooth.enabled", "enableVrrFrameSmoothing", "Frame smoothing", "Frame smoothing", VrrSection.Smoothing, VrrRisk.Normal, 3, "high",
            "Delays some frames slightly so that alternating short and long frames become even. That keeps the refresh rate, and with it the brightness of an OLED or VA panel, steadier.",
            "Off gives the lowest latency, and more flicker when frame times are uneven.",
            new(3, "On"), new(0, "Off")),
        Number("smooth.max", "vrrDeflickerMaxUs", "Longest delay", "Frame smoothing", VrrSection.Smoothing, VrrRisk.Normal, 3000, 0, 20_000, 100, "µs", "high",
            "The most that smoothing may delay one frame. 0 turns smoothing off.",
            "A higher limit evens out larger differences and adds that much latency to some frames."),
        Number("smooth.strength", "vrrMonAdj", "Strength", "Frame smoothing", VrrSection.Smoothing, VrrRisk.Normal, 50, 0, 100, 5, "%", "medium",
            "How much of the difference between odd and even frames is corrected with each frame.", "Higher corrects faster, and adds its delay sooner."),
        Number("smooth.pulsar", "vrrDeflickerMaxPulsar", "Longest delay on G-SYNC Pulsar", "Frame smoothing", VrrSection.Smoothing, VrrRisk.Normal, 60, 0, 100, 5, "%", "medium",
            "An extra limit on Pulsar displays, as a share of the shortest frame time. Other displays ignore it.", "As with the longest delay: higher means smoother and a little later."),

        Switch("vrr.always", "VRRAlwaysOn", "Keep VRR always on", "When VRR is active", VrrSection.Behavior, VrrRisk.Caution, 0, "medium",
            "Keeps variable refresh active even when no program asks for it, including on the desktop.",
            "A common cause of flicker on the desktop, especially on OLED and VA panels."),
        Choice("vrr.tearing", "forceVrrTearingMode", "Tearing", "When VRR is active", VrrSection.Behavior, VrrRisk.Caution, 0, "medium",
            "Overrides whether a frame may be shown immediately, mid-refresh, or must wait its turn.",
            "Allowing it lowers latency and can show torn frames. Never allowing it can add latency above the display's top refresh rate.",
            new(0, "Each program decides"), new(1, "Always allow"), new(2, "Never allow")),
        Switch("vrr.noos", "disableOSVRR", "Turn off Windows' own VRR", "When VRR is active", VrrSection.Behavior, VrrRisk.Caution, 0, "medium",
            "Stops the driver offering Windows the variable refresh it uses for windowed and older games. NVIDIA's own G-SYNC isn't affected.",
            "Games that relied on the Windows setting run at a fixed refresh rate."),
        Bits("detect.dp", 0x03, "Detect VRR over DisplayPort", "Finds variable refresh support through DisplayPort Adaptive-Sync.",
            "Off, displays on DisplayPort may no longer be seen as VRR displays."),
        Bits("detect.hdmi", 0x10, "Detect VRR over HDMI", "Finds variable refresh support through the HDMI data the display sends.",
            "Off, displays on HDMI may no longer be seen as VRR displays."),
        Bits("detect.multi", 0x04, "VRR with several displays", "Allows variable refresh while more than one display is active.",
            "Off, variable refresh may stop working as soon as a second display is on."),
        Number("limit.max", "vrrMaxRRx1k", "Highest VRR refresh rate", "Refresh limits", VrrSection.Behavior, VrrRisk.Caution, 0, 0, 1_000_000, 1000, "Hz", "high",
            "Caps the refresh rate while variable refresh is active, by adding blank lines to each frame. 0 means no cap.",
            "Below twice the display's minimum there is no room left for frame doubling. A display may also reject the changed timing and go black.") with { Scale = 1000, MinAboveZero = 60_000 },
        Number("limit.vblank", "vrrVblankExtension", "Extra blank lines", "Refresh limits", VrrSection.Behavior, VrrRisk.Caution, 0x3FFF, 0, 0xFFFF, 256, "lines", "medium",
            "How far the slowest frame may be stretched. Only used when the display doesn't report its minimum refresh rate.",
            "A value the display can't handle can make it lose the picture."),
        Number("limit.cooldown", "vblCooldownTimeMs", "Blanking update pause", "Refresh limits", VrrSection.Behavior, VrrRisk.Caution, 10_000, 0, 600_000, 500, "ms", "medium",
            "The shortest time between two updates of the driver's blanking policy.", "The visible effect isn't well understood."),

        Switch("cursor.release", "enableVrrCursorRelease", "Move the cursor while a game stalls", "Cursor while no frames arrive", VrrSection.Cursor, VrrRisk.Caution, 1, "medium",
            "With variable refresh the screen waits for the next frame. This lets the driver refresh it for the mouse cursor alone.",
            "Off, the cursor can freeze in menus and loading screens."),
        Number("cursor.rate", "minVrrCursorFPS", "Lowest cursor refresh rate", "Cursor while no frames arrive", VrrSection.Cursor, VrrRisk.Normal, 30, 0, 240, 1, "Hz", "medium",
            "How often the cursor is refreshed when the game delivers nothing. 0 means never.", "Each extra refresh can show as a small step in brightness on OLED."),
        Number("cursor.margin", "vrrCursorMarginUs", "Cursor safety gap", "Cursor while no frames arrive", VrrSection.Cursor, VrrRisk.Normal, 1500, 0, 20_000, 100, "µs", "medium",
            "The cursor is only refreshed when the next game frame is expected later than this, so the two don't collide.", "Too low, and a cursor refresh can delay a game frame."),

        Choice("smart.mode", "vrrSmartDetection", "Smart detection", "Smart detection", VrrSection.Experimental, VrrRisk.Experimental, 0, "medium",
            "Lets the driver look for stuttering or near-still content and, when it finds some, appears to hold a constant refresh rate instead of following each frame.",
            "While it is triggered, variable refresh is effectively off, so you may see stutter or tearing.",
            new(0, "Off"), new(5, "Near-still content"), new(6, "Uneven frame times"), new(7, "Both")),
        Smart("smart.still", "vrrSlideShowModeThresholdMs", "Near-still: frame time", 1000, 20, 60_000, 50, "ms", "A single frame longer than this counts as near-still. The driver has fixed values for some panels."),
        Smart("smart.stillhold", "vrrSlideShowModePeriodMs", "Near-still: hold time", 2000, 0, 60_000, 100, "ms", "How long it stays triggered after the last slow frame."),
        Smart("smart.trigger", "vrrEntropyThreshold", "Uneven: trigger level", 100, 1, 10_000, 5, "", "The unevenness score, in hundredths, that triggers detection. 100 is one frame taking twice as long as the one before."),
        Smart("smart.floor", "vrrEntropyDecrease", "Uneven: taken off per frame", 30, 0, 1000, 5, "", "Taken off the score with every frame, in hundredths, so that small differences never add up."),
        Smart("smart.decay", "vrrEntropyDecay", "Uneven: kept per frame", 1000, 1, 1000, 10, "‰", "How much of the score is kept with each frame. 1000‰ keeps all of it. 0 would switch the detector off, so it isn't offered."),
        Smart("smart.ceiling", "vrrEntropyMax", "Uneven: highest score", 6000, 100, 100_000, 100, "", "The score never rises above this, in hundredths. It also decides how long a burst keeps detection triggered."),
        Smart("smart.hold", "vrrEntropyDelayPeriodMs", "Uneven: hold time", 500, 0, 60_000, 50, "ms", "How long it stays triggered after the score was last above the trigger level."),
        Smart("smart.exit", "vrrHysteresisParam", "Leaving the out-of-range state", 500_000, 0, 5_000_000, 10_000, "ns", "How far the frame time must drop below the slowest the display allows before the driver treats it as back in range."),

        Switch("exp.strict", "enableVrrDisplayValidation", "Strict display check", "Display timing", VrrSection.Experimental, VrrRisk.Experimental, 0, "low",
            "Refuses variable refresh for a group of displays that isn't already using it.", "Variable refresh can stop being offered."),
        Choice("exp.timing", "GsyncTimingOptimizationPolicy", "Optimised display timing", "Display timing", VrrSection.Experimental, VrrRisk.Experimental, 0, "low",
            "Whether the driver may use a prepared timing for displays it knows.", "The display's timing changes, which it may not accept.",
            new(0, "Allowed"), new(1, "Not allowed")),
        Switch("exp.blanking", "bIgnoreBlankingReqForDRR", "VRR with very short blanking", "Display timing", VrrSection.Experimental, VrrRisk.Experimental, 0, "medium",
            "Allows variable refresh in display modes with less blanking time than the driver normally asks for.", "The picture can flicker or drop out in those modes."),
        Number("exp.lookahead", "RmVrrMaxFrameDeltaOverride", "Look-ahead limit", "Resource manager", VrrSection.Experimental, VrrRisk.Experimental, 0, 0, 1000, 10, "ms", "low",
            "Limits how far ahead the driver predicts the next refresh. 0 uses the driver's own 100 ms.", "The visible effect isn't known."),
        new("exp.mclk", "RmInternalVrrMclkOn2h1or", "Keep memory clock up when one output uses two heads", "Resource manager", VrrSection.Experimental, VrrRisk.Experimental, VrrEditor.Choice)
        {
            DefaultNote = "Driver decides", Confidence = "low",
            Options = [new(null, "Driver decides"), new(1, "On"), new(0, "Off")],
            Effect = "Keeps the memory clock from dropping when very high resolutions and refresh rates are driven by two display heads at once. Recent cards do this already.",
            SideEffect = "Off can cause flicker or dropouts in those modes. On can raise idle power use.",
        },
    ];

    private static readonly Dictionary<string, List<VrrSetting>> ByValue =
        All.GroupBy(s => s.ValueName, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

    /// <summary>The registry values, each once.</summary>
    public static IReadOnlyList<string> ValueNames { get; } = All.Select(s => s.ValueName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public static bool IsManaged(string valueName) => ByValue.ContainsKey(valueName);

    public static IReadOnlyList<VrrSetting> For(string valueName) => ByValue.GetValueOrDefault(valueName) ?? [];

    public static VrrSetting Find(string id) => All.First(s => s.Id == id);

    /// <summary>The names in the spelling the driver uses, for messages.</summary>
    public static string TitleOf(string valueName) => string.Join(" / ", For(valueName).Select(s => s.Title)) is { Length: > 0 } t ? t : valueName;

    public static string Describe(string valueName, uint? stored) => For(valueName) is { Count: > 0 } s
        ? s.Count == 1 ? s[0].Describe(stored) : string.Join(", ", s.Select(x => $"{x.Title}: {x.Describe(stored)}"))
        : stored?.ToString(CultureInfo.InvariantCulture) ?? "not set";

    /// <summary>
    /// Why a new value is refused, or null. Removing a value is always fine. Where settings share a value, the bits none of
    /// them owns must stay as they are.
    /// </summary>
    public static string? Problem(string valueName, uint? stored, uint? proposed)
    {
        if (!ByValue.TryGetValue(valueName, out var settings)) return $"{valueName} is not a setting Amethyst manages.";
        if (proposed is not { } v) return null;
        if (settings[0].Mask == 0) return settings[0].Problem(v);
        var owned = settings.Aggregate(0u, (m, s) => m | s.Mask);
        return ((v ^ (stored ?? settings[0].Default ?? 0)) & ~owned) == 0 ? null : $"{valueName}: the change would touch bits Amethyst doesn't know.";
    }

    private static VrrSetting Number(string id, string value, string title, string group, VrrSection section, VrrRisk risk, uint def, uint min, uint max, uint step, string unit, string confidence, string effect, string side) =>
        new(id, value, title, group, section, risk, VrrEditor.Number) { Default = def, Min = min, Max = max, Step = step, Unit = unit, Confidence = confidence, Effect = effect, SideEffect = side };

    private static VrrSetting Switch(string id, string value, string title, string group, VrrSection section, VrrRisk risk, uint def, string confidence, string effect, string side) =>
        new(id, value, title, group, section, risk, VrrEditor.Switch) { Default = def, Confidence = confidence, Effect = effect, SideEffect = side };

    private static VrrSetting Choice(string id, string value, string title, string group, VrrSection section, VrrRisk risk, uint def, string confidence, string effect, string side, params VrrOption[] options) =>
        new(id, value, title, group, section, risk, VrrEditor.Choice) { Default = def, Confidence = confidence, Effect = effect, SideEffect = side, Options = options };

    private static VrrSetting Bits(string id, uint mask, string title, string effect, string side) =>
        new(id, "enableAdaptiveSync", title, "Display detection", VrrSection.Behavior, VrrRisk.Caution, VrrEditor.Switch) { Default = 0x17, Mask = mask, On = mask, Confidence = "high", Effect = effect, SideEffect = side };

    private static VrrSetting Smart(string id, string value, string title, uint def, uint min, uint max, uint step, string unit, string effect) =>
        Number(id, value, title, "Smart detection tuning", VrrSection.Experimental, VrrRisk.Experimental, def, min, max, step, unit, "medium", effect, "Does nothing unless smart detection is on.");
}

/// <summary>What a value in the adapter's key holds now.</summary>
/// <param name="Value">The number, or null when the value isn't there.</param>
/// <param name="Foreign">It is there, but not as a number the driver reads, so Amethyst leaves it alone.</param>
public sealed record VrrStored(uint? Value, bool Foreign = false)
{
    /// <summary>The driver takes a DWORD, or four raw bytes.</summary>
    public static VrrStored From(Registry.RegistrySnapshot s)
    {
        if (!s.Existed) return new((uint?)null);
        if (s.Kind == "dword" && Number(s.Data) is { } n) return new(n);
        if (s.Kind == "binary" && s.Data is { Length: 8 } hex && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var big)) return new(System.Buffers.Binary.BinaryPrimitives.ReverseEndianness(big));
        return new(null, true);
    }

    private static uint? Number(string? text) =>
        uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var u) ? u
        : int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i) ? unchecked((uint)i) : null;
}

/// <summary>One registry value going from what the preview showed to what was chosen. Null means "not there".</summary>
public sealed record VrrChange(string Name, uint? From, uint? To);

/// <summary>One line of the preview.</summary>
public sealed record VrrPreviewRow(VrrSetting Setting, string Current, string Proposed, string Default, VrrSupport Support, string Registry);

/// <summary>The changes chosen on the page but not applied yet. Holds no more than that: nothing is written from here.</summary>
public sealed class VrrPlan(IReadOnlyDictionary<string, VrrStored> current)
{
    private readonly Dictionary<string, uint?> _pending = new(StringComparer.OrdinalIgnoreCase);

    public uint? Current(VrrSetting s) => current.GetValueOrDefault(s.ValueName)?.Value;
    public bool IsForeign(VrrSetting s) => current.GetValueOrDefault(s.ValueName)?.Foreign == true;
    public uint? Proposed(VrrSetting s) => _pending.TryGetValue(s.ValueName, out var v) ? v : Current(s);
    public bool IsPending(VrrSetting s) => _pending.ContainsKey(s.ValueName) && (s.Own(Proposed(s)) != s.Own(Current(s)) || s.Mask == 0);
    public int Count => VrrCatalog.All.Count(IsPending);
    public bool IsEmpty => _pending.Count == 0;
    public void Clear() => _pending.Clear();

    /// <summary>Takes over another plan's choices after the values were read again, except where the value underneath changed.</summary>
    public void TakeOver(VrrPlan older)
    {
        foreach (var c in older.Changes())
            if (current.GetValueOrDefault(c.Name) is var now && now?.Foreign != true && now?.Value == c.From) _pending[c.Name] = c.To;
    }

    /// <summary>Chooses a new value. Returns why not when it isn't allowed; the plan then stays as it was.</summary>
    public string? Set(VrrSetting s, uint? part)
    {
        if (IsForeign(s)) return $"{s.Title} holds something the driver doesn't read, so Amethyst leaves it alone.";
        var stored = Current(s);
        var value = s.Compose(Proposed(s), part);
        // Back to what the driver works with now, however that is written: nothing to change.
        if (s.Effective(value) == s.Effective(stored)) value = stored;
        if (VrrCatalog.Problem(s.ValueName, stored, value) is { } why && value != stored) return why;
        Put(s, value);
        return null;
    }

    /// <summary>Back to the driver's default: the value is removed, or for a shared value, this setting's bits are put back.</summary>
    public void Reset(VrrSetting s)
    {
        if (IsForeign(s)) return;
        if (s.Mask == 0) Put(s, null);
        else Set(s, null);
    }

    private void Put(VrrSetting s, uint? value)
    {
        if (value == Current(s)) _pending.Remove(s.ValueName);
        else _pending[s.ValueName] = value;
    }

    public List<VrrChange> Changes() => _pending.Select(p => new VrrChange(p.Key, current.GetValueOrDefault(p.Key)?.Value, p.Value)).ToList();

    public List<VrrPreviewRow> Preview(VrrCompatibility compatibility) => VrrCatalog.All.Where(IsPending).Select(s => new VrrPreviewRow(s,
        s.Describe(Current(s)), s.Describe(Proposed(s)), s.DescribeDefault(), compatibility.Of(s.ValueName),
        $"{s.ValueName}: {Raw(Current(s))} → {Raw(Proposed(s))}")).ToList();

    internal static string Raw(uint? v) => v is { } n ? $"0x{n:X}" : "not set";
}
