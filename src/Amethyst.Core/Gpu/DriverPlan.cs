using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Nvidia;

namespace Amethyst.Core.Gpu;

public enum DriverStep { Fresh, Update, Same, Downgrade }

/// <summary>The release Amethyst suggests, and why it is that one.</summary>
public sealed record DriverChoice(DriverRelease? Release, bool IsPreferred, string Reason);

/// <summary>
/// Which NVIDIA driver to suggest. 617.14 is the preferred one, but only NVIDIA's own list for this graphics card and this
/// Windows decides whether it applies. Nothing here installs anything.
/// </summary>
public static class DriverPlan
{
    public const string PreferredNvidia = "617.14";

    /// <summary>
    /// The preferred version when NVIDIA offers it for this PC. Otherwise the nearest one that it does offer: from the same
    /// branch if there is one, else the nearest version.
    /// </summary>
    public static DriverChoice Choose(IReadOnlyList<DriverRelease> compatible, string preferred = PreferredNvidia)
    {
        if (compatible.FirstOrDefault(r => r.Version == preferred && !r.Studio) is { } exact) return new(exact, true, $"{preferred} is Amethyst's preferred driver, and NVIDIA offers it for this graphics card and Windows version.");
        if (compatible.FirstOrDefault(r => r.Version == preferred) is { } studio) return new(studio, true, $"{preferred} is offered for this PC as a Studio driver.");
        if (compatible.Count == 0) return new(null, false, "NVIDIA lists no driver for this graphics card and Windows version.");
        var ordered = compatible.OrderBy(r => r.Studio).ThenByDescending(r => r.Version, Versions).ToList();
        var branch = Branch(preferred);
        var near = ordered.Where(r => Branch(r.Version) == branch).MinBy(r => Distance(r.Version, preferred));
        if (near != null) return new(near, false, $"NVIDIA doesn't offer {preferred} for this PC. {near.Version} is the nearest version from the same generation.");
        near = ordered.MinBy(r => Distance(r.Version, preferred))!;
        var newest = ordered[0];
        return new(near, false, near.Version == newest.Version && GpuDetection.CompareVersions(newest.Version, preferred) < 0
            ? $"NVIDIA doesn't offer {preferred} for this graphics card: its drivers end at {near.Version}, which is the one to use."
            : $"NVIDIA doesn't offer {preferred} for this PC. {near.Version} is the nearest version it does offer.");
    }

    public static readonly IComparer<string> Versions = Comparer<string>.Create(GpuDetection.CompareVersions);

    private static string Branch(string version) => version.Split('.')[0];

    private static decimal Distance(string a, string b)
    {
        static decimal N(string v) => decimal.TryParse(v, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0;
        return Math.Abs(N(a) - N(b));
    }

    /// <summary>The newest release for this PC. Game Ready before Studio when both have the same version.</summary>
    public static DriverRelease? Latest(IEnumerable<DriverRelease> compatible) => compatible.OrderByDescending(r => r.Version, Versions).ThenBy(r => r.Studio).FirstOrDefault();

    public static DriverStep Compare(string? installed, string target) =>
        string.IsNullOrEmpty(installed) ? DriverStep.Fresh : GpuDetection.CompareVersions(target, installed) switch { > 0 => DriverStep.Update, 0 => DriverStep.Same, _ => DriverStep.Downgrade };

    public static string Describe(DriverStep step, string? installed) => step switch
    {
        DriverStep.Fresh => "New installation", DriverStep.Update => $"Update from {installed}", DriverStep.Same => "Installed now", _ => $"Older than your {installed}",
    };

    /// <summary>
    /// Whether the installed version was Game Ready or Studio. Windows doesn't record it, so this only answers when NVIDIA
    /// released that version as one of the two.
    /// </summary>
    public static string? EditionOf(string? installed, IReadOnlyList<DriverRelease> releases)
    {
        var editions = releases.Where(r => r.Version == installed).Select(r => r.Edition).Distinct().ToList();
        return editions.Count == 1 ? editions[0] : null;
    }
}

/// <summary>What is known about the graphics driver that is installed now.</summary>
public sealed record InstalledDriver(GpuAdapter Adapter)
{
    /// <summary>"R615". Null when the driver doesn't say.</summary>
    public string? Branch { get; init; }
    /// <summary>"DCH" or "Standard". Null when it can't be told.</summary>
    public string? PackageType { get; init; }
    public Authenticode.Result? Signature { get; init; }

    public static InstalledDriver? ReadNvidia()
    {
        var a = GpuDetection.Adapters().FirstOrDefault(x => x.Vendor == GpuVendor.Nvidia);
        if (a == null) return null;
        string? branch = null, type = null;
        try { if (Nvapi.IsAvailable(out _)) branch = BranchName(Nvapi.GetDriverBranch()); }
        catch (Exception ex) { Log.Warn("NVIDIA driver branch: " + ex.Message); }
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\nvlddmkm");
            type = TypeOf(k?.GetValue("ImagePath") as string);
        }
        catch (Exception ex) { Log.Warn("NVIDIA driver type: " + ex.Message); }
        return new(a) { Branch = branch, PackageType = type, Signature = a.InfFile is { } inf ? InfSignature.Verify(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "INF", inf)) : null };
    }

    internal static string? BranchName(string? nvapi) => nvapi != null && System.Text.RegularExpressions.Regex.Match(nvapi, @"^r(\d{3})", System.Text.RegularExpressions.RegexOptions.IgnoreCase) is { Success: true } m ? "R" + m.Groups[1].Value : null;

    /// <summary>DCH drivers run from Windows' driver store; the older kind copied itself to System32\drivers.</summary>
    internal static string? TypeOf(string? imagePath) => imagePath == null ? null : imagePath.Contains(@"DriverStore\FileRepository", StringComparison.OrdinalIgnoreCase) ? "DCH"
        : imagePath.Contains(@"System32\drivers", StringComparison.OrdinalIgnoreCase) ? "Standard" : null;
}

/// <summary>Asks Windows whether a driver's INF file is covered by a valid signature, and whose.</summary>
public static class InfSignature
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SignerInfo
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Catalog;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Signer;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string SignerVersion;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupVerifyInfFileW(string inf, IntPtr platform, ref SignerInfo info);

    public static Authenticode.Result Verify(string inf)
    {
        if (!File.Exists(inf)) return new(false, null, "Its INF file is missing.");
        var info = new SignerInfo { Size = Marshal.SizeOf<SignerInfo>() };
        return SetupVerifyInfFileW(inf, IntPtr.Zero, ref info)
            ? new(true, info.Signer, string.IsNullOrEmpty(info.Signer) ? "Signed." : $"Signed by {info.Signer}.")
            : new(false, null, $"Windows says it has no valid signature (0x{Marshal.GetLastWin32Error():X8}).");
    }
}
