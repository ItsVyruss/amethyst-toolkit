namespace Amethyst.Core.Benchmark;

/// <summary>The statistics behind averages, variation and comparisons. Pure functions.</summary>
public static class BenchStats
{
    public static double Mean(IReadOnlyCollection<double> v) => v.Count == 0 ? double.NaN : v.Sum() / v.Count;

    /// <summary>Sample standard deviation (n − 1). 0 with fewer than two values.</summary>
    public static double StdDev(IReadOnlyCollection<double> v)
    {
        if (v.Count < 2) return 0;
        var m = Mean(v);
        return Math.Sqrt(v.Sum(x => (x - m) * (x - m)) / (v.Count - 1));
    }

    /// <summary>Coefficient of variation in percent. Null when it can't be told: one value, or an average of zero.</summary>
    public static double? VariationPercent(IReadOnlyCollection<double> v) =>
        v.Count < 2 || Mean(v) is 0 or double.NaN ? null : 100 * StdDev(v) / Math.Abs(Mean(v));

    /// <summary>Percentile (0 to 100) with linear interpolation between the two nearest values.</summary>
    public static double Percentile(IReadOnlyList<double> sorted, double percent)
    {
        if (sorted.Count == 0) return double.NaN;
        var at = Math.Clamp(percent, 0, 100) / 100 * (sorted.Count - 1);
        var low = (int)at;
        return low + 1 >= sorted.Count ? sorted[low] : sorted[low] + (at - low) * (sorted[low + 1] - sorted[low]);
    }

    public static double Median(IEnumerable<double> v) => Percentile(v.Order().ToList(), 50);

    /// <summary>The geometric mean, for combining rates in different units into one index.</summary>
    public static double GeoMean(IReadOnlyCollection<double> v) => v.Count == 0 || v.Any(x => x <= 0) ? double.NaN : Math.Exp(v.Sum(Math.Log) / v.Count);

    /// <summary>Change from one value to another in percent of the first. Null when the first is zero.</summary>
    public static double? PercentChange(double before, double after) =>
        before == 0 || !double.IsFinite(before) || !double.IsFinite(after) ? null : 100 * (after - before) / Math.Abs(before);

    /// <summary>
    /// Welch's confidence interval for the difference of two averages (after − before). It doesn't assume that both sides
    /// vary equally. Needs at least two values on each side.
    /// </summary>
    public static (double Low, double High) DifferenceInterval(IReadOnlyCollection<double> before, IReadOnlyCollection<double> after, double confidence)
    {
        if (before.Count < 2 || after.Count < 2) return (double.NegativeInfinity, double.PositiveInfinity);
        var diff = Mean(after) - Mean(before);
        double a = Math.Pow(StdDev(before), 2) / before.Count, b = Math.Pow(StdDev(after), 2) / after.Count;
        if (a + b == 0) return (diff, diff);
        var df = (a + b) * (a + b) / (a * a / (before.Count - 1) + b * b / (after.Count - 1));
        var half = StudentT(1 - (1 - confidence) / 2, df) * Math.Sqrt(a + b);
        return (diff - half, diff + half);
    }

    /// <summary>The value below which Student's t lies with probability <paramref name="p"/> (above one half).</summary>
    public static double StudentT(double p, double df)
    {
        if (p <= 0.5) return p == 0.5 ? 0 : -StudentT(1 - p, df);
        double low = 0, high = 1;
        while (StudentCdf(high, df) < p && high < 1e9) high *= 2;
        for (var i = 0; i < 100; i++)
        {
            var mid = (low + high) / 2;
            if (StudentCdf(mid, df) < p) low = mid; else high = mid;
        }
        return (low + high) / 2;
    }

    private static double StudentCdf(double t, double df) => 1 - 0.5 * IncompleteBeta(df / (df + t * t), df / 2, 0.5);

    /// <summary>Regularised incomplete beta function by its continued fraction (Lentz).</summary>
    internal static double IncompleteBeta(double x, double a, double b)
    {
        if (x <= 0) return 0;
        if (x >= 1) return 1;
        if (x > (a + 1) / (a + b + 2)) return 1 - IncompleteBeta(1 - x, b, a);
        var front = Math.Exp(LogGamma(a + b) - LogGamma(a) - LogGamma(b) + a * Math.Log(x) + b * Math.Log(1 - x)) / a;
        const double tiny = 1e-300;
        double f = 1, c = 1, d = 0;
        for (var i = 0; i <= 500; i++)
        {
            var m = i / 2;
            var n = i == 0 ? 1 : i % 2 == 0 ? m * (b - m) * x / ((a + 2 * m - 1) * (a + 2 * m)) : -(a + m) * (a + b + m) * x / ((a + 2 * m) * (a + 2 * m + 1));
            d = 1 + n * d; if (Math.Abs(d) < tiny) d = tiny;
            d = 1 / d;
            c = 1 + n / c; if (Math.Abs(c) < tiny) c = tiny;
            f *= c * d;
            if (Math.Abs(1 - c * d) < 1e-12) break;
        }
        return front * (f - 1);
    }

    private static double LogGamma(double x)
    {
        ReadOnlySpan<double> k = [676.5203681218851, -1259.1392167224028, 771.32342877765313, -176.61502916214059, 12.507343278686905, -0.13857109526572012, 9.9843695780195716e-6, 1.5056327351493116e-7];
        if (x < 0.5) return Math.Log(Math.PI / Math.Sin(Math.PI * x)) - LogGamma(1 - x);
        x -= 1;
        var s = 0.99999999999980993;
        for (var i = 0; i < k.Length; i++) s += k[i] / (x + i + 1);
        var t = x + 7.5;
        return 0.5 * Math.Log(2 * Math.PI) + (x + 0.5) * Math.Log(t) - t + Math.Log(s);
    }
}

/// <summary>
/// Counts durations in buckets about 1.5% wide, so percentiles of millions of operations need neither their own memory for each
/// one nor a sort that would disturb the measurement.
/// </summary>
public sealed class LatencyHistogram
{
    private const int PerOctave = 48;
    private readonly long[] _buckets = new long[PerOctave * 40];
    public long Count { get; private set; }
    public double Sum { get; private set; }
    public double Max { get; private set; }
    public double Average => Count == 0 ? double.NaN : Sum / Count;

    /// <param name="value">In microseconds; anything under a thousandth counts as that.</param>
    public void Add(double value)
    {
        _buckets[Math.Clamp((int)(Math.Log2(Math.Max(value, 0.001) * 1000) * PerOctave), 0, _buckets.Length - 1)]++;
        Count++;
        Sum += value;
        Max = Math.Max(Max, value);
    }

    public double Percentile(double percent)
    {
        if (Count == 0) return double.NaN;
        var target = Math.Max(1, (long)Math.Ceiling(percent / 100 * Count));
        long seen = 0;
        for (var i = 0; i < _buckets.Length; i++)
            if ((seen += _buckets[i]) >= target) return Math.Min(Max, Math.Pow(2, (i + 0.5) / PerOctave) / 1000);
        return Max;
    }
}
