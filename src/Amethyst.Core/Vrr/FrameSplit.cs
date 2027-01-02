using System.Globalization;

namespace Amethyst.Core.Vrr;

/// <summary>
/// The driver value that decides when low framerate compensation (LFC) starts showing frames more than once.
/// The meaning of its bits comes from Orbmu2k's analysis of driver 621.12 (see docs/GSYNC.md):
/// bits 0-7 are the weight, in percent, given to the multiplier already in use (lower holds on to it longer),
/// bit 16 takes the lowest multiplier that fits, and bit 17 turns the weighting off. The other bits aren't read.
/// </summary>
public readonly record struct FrameSplit(uint Raw)
{
    public const string ValueName = "vrrFrameSplitBehavior";
    private const uint Base = 0x8000_0000, Lowest = 0x1_0000, NoHold = 0x2_0000;

    public static readonly FrameSplit DriverDefault = new(0x8000_0055);
    public static readonly FrameSplit LowestMultiplier = new(0x8001_0055);

    public bool TakesLowest => (Raw & Lowest) != 0;

    /// <summary>1 treats every multiplier the same; less than 1 favours the one in use.</summary>
    public double Weight => (Raw & NoHold) != 0 ? 1 : (Raw & 0xFF) / 100.0;

    /// <summary>How strongly the multiplier in use is preferred, 0 to 100%. NVIDIA's default is 15%.</summary>
    public int Hold => Math.Clamp((int)Math.Round((1 - Weight) * 100), 0, 100);

    /// <summary>NVIDIA's own rule with a different preference for the multiplier in use.</summary>
    public static FrameSplit WithHold(int percent) =>
        percent is >= 0 and <= 100 ? new(Base | (uint)(100 - percent)) : throw new ArgumentOutOfRangeException(nameof(percent));

    /// <summary>Whether Amethyst would write this value: the default, the lowest-multiplier rule, or a hold of 0-100%.</summary>
    public bool IsOffered => Raw == LowestMultiplier.Raw || (Raw & 0xFFFF_FF00) == Base && (Raw & 0xFF) <= 100;

    public string Describe() => Raw == DriverDefault.Raw ? "NVIDIA default"
        : Raw == LowestMultiplier.Raw ? "Lowest multiplier"
        : TakesLowest ? $"Lowest multiplier (0x{Raw:X8})"
        : IsOffered ? $"Custom, {Hold}% hold" : string.Create(CultureInfo.InvariantCulture, $"Custom value 0x{Raw:X8}");
}

/// <summary>A display's variable refresh range in Hz.</summary>
public readonly record struct VrrRange(double Min, double Max)
{
    public bool IsValid => Min >= 1 && Max > Min && Max <= 2000;
    /// <summary>Showing each frame twice only fits when the top of the range is at least twice the bottom.</summary>
    public bool FitsDoubling => Max >= 2 * Min;
    internal double ShortestMs => 1000 / Max;
    internal double LongestMs => 1000 / Min;
}

/// <summary>Where doubling starts when the frame rate falls, and where it ends when it rises again. Null when it never does.</summary>
public sealed record LfcThresholds(double StartsBelow, double EndsAbove)
{
    public bool SinglePoint => EndsAbove - StartsBelow < 0.1;
}

/// <summary>
/// Predicts what a display will do at a steady frame rate. A frame lasting T can be shown n times for T/n each, as long as
/// T/n is within the display's range. The driver's own rule takes the n that lands nearest the middle of the range, with
/// the distance of the n in use scaled by <see cref="FrameSplit.Weight"/>; the lowest-multiplier rule takes the first that fits.
/// A prediction only: nothing here reads the display or the driver.
/// </summary>
public static class LfcModel
{
    private const double Tolerance = 1e-9;

    /// <summary>How often each frame is shown, given how often it is shown now.</summary>
    public static int Multiplier(double fps, int inUse, VrrRange range, FrameSplit rule)
    {
        if (!(fps > 0) || !range.IsValid) return 1;
        var frame = 1000 / fps;
        var lowest = Math.Max(1, (int)Math.Ceiling(frame / range.LongestMs - Tolerance));
        var highest = (int)Math.Floor(frame / range.ShortestMs + Tolerance);
        if (lowest > highest) return 1; // nothing fits: faster than the display, or a range too narrow to double in
        if (rule.TakesLowest) return lowest;
        var middle = (range.ShortestMs + range.LongestMs) / 2;
        return Enumerable.Range(lowest, highest - lowest + 1)
            .MinBy(n => Math.Abs(frame / n - middle) * (n == inUse ? rule.Weight : 1));
    }

    public static double RefreshHz(double fps, int inUse, VrrRange range, FrameSplit rule) => fps * Multiplier(fps, inUse, range, rule);

    /// <summary>
    /// The frame rates at which 1x turns into 2x and back. Solving "both distances are equal" for the frame time gives
    /// middle·(1+w)/(w+½) on the way down and middle·(1+w)/(1+w/2) on the way up; the display's range limits both.
    /// </summary>
    public static LfcThresholds? Doubling(VrrRange range, FrameSplit rule)
    {
        if (!range.IsValid || !range.FitsDoubling) return null;
        double start = range.LongestMs, end = range.LongestMs;
        if (!rule.TakesLowest)
        {
            var middle = (range.ShortestMs + range.LongestMs) / 2;
            var w = rule.Weight;
            start = middle * (1 + w) / (w + 0.5);
            // Without any weight the distance of the one in use is always zero: it is only left when it no longer fits.
            end = w == 0 ? 0 : middle * (1 + w) / (1 + w / 2);
        }
        double Fps(double ms) => 1000 / Math.Clamp(ms, 2 * range.ShortestMs, range.LongestMs);
        return new(Fps(start), Fps(end));
    }
}
