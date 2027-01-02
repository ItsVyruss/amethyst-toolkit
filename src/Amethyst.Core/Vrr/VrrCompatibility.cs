using System.Text;

namespace Amethyst.Core.Vrr;

/// <summary>What is known about one setting on the installed driver.</summary>
public enum VrrSupport
{
    /// <summary>This exact driver was analysed.</summary>
    Confirmed,
    /// <summary>The driver contains the setting's name, but whether it still does the same hasn't been checked.</summary>
    Untested,
    /// <summary>The driver doesn't contain the name, so the setting would do nothing.</summary>
    NotRecognised,
    /// <summary>The driver file couldn't be checked.</summary>
    Unknown,
}

/// <summary>Which settings the installed driver knows. Worked out again for every driver, and again in the elevated worker.</summary>
public sealed record VrrCompatibility(string? DriverVersion, IReadOnlyDictionary<string, VrrSupport> Settings, string? Problem = null)
{
    public bool IsAnalysedDriver => DriverVersion == VrrCatalog.AnalysedDriver;

    public VrrSupport Of(string valueName) => Settings.GetValueOrDefault(valueName, VrrSupport.Unknown);

    /// <summary>Only a setting the driver is known to read may be written. An untested one also needs the user's consent.</summary>
    public bool CanWrite(string valueName) => Of(valueName) is VrrSupport.Confirmed or VrrSupport.Untested;

    public int Recognised => Settings.Values.Count(s => s is VrrSupport.Confirmed or VrrSupport.Untested);

    /// <param name="found">The names found in the driver file, or null when it couldn't be read.</param>
    public static VrrCompatibility Evaluate(string? driverVersion, IReadOnlySet<string>? found, string? problem = null)
    {
        var analysed = driverVersion == VrrCatalog.AnalysedDriver;
        return new(driverVersion, VrrCatalog.ValueNames.ToDictionary(n => n, n =>
            driverVersion == null ? VrrSupport.Unknown
            : found == null ? analysed ? VrrSupport.Confirmed : VrrSupport.Unknown
            : !found.Contains(n) ? VrrSupport.NotRecognised
            : analysed ? VrrSupport.Confirmed : VrrSupport.Untested, StringComparer.OrdinalIgnoreCase), problem);
    }

    public string Summary => DriverVersion == null ? "The driver version couldn't be read, so nothing can be changed."
        : IsAnalysedDriver ? $"Driver {DriverVersion} is the one these settings were analysed on."
        : Settings.Values.All(s => s == VrrSupport.Unknown) ? $"Amethyst couldn't check driver {DriverVersion}, so nothing can be changed. {Problem}".TrimEnd()
        : Recognised == 0 ? $"Driver {DriverVersion} doesn't contain any of these settings."
        : $"Driver {DriverVersion} contains {(Recognised == Settings.Count ? "all" : $"{Recognised} of")} {Settings.Count} settings, but they were analysed on {VrrCatalog.AnalysedDriver}. They may behave differently.";

    public static string Label(VrrSupport s) => s switch
    {
        VrrSupport.Confirmed => "Confirmed on this driver",
        VrrSupport.Untested => "Untested on this driver",
        VrrSupport.NotRecognised => "Not in this driver",
        _ => "Can't be checked",
    };
}

/// <summary>
/// Looks for setting names inside the driver file. The display driver stores the names it looks up as UTF-16 text and the
/// resource manager as plain text. Only reads the file.
/// </summary>
public static class DriverNames
{
    public static HashSet<string> Find(Stream driver, IReadOnlyCollection<string> names, int blockSize = 4 << 20)
    {
        var wanted = names.SelectMany(n => new[] { (Name: n, Bytes: Encoding.Unicode.GetBytes(n), Width: 2), (Name: n, Bytes: Encoding.ASCII.GetBytes(n), Width: 1) }).ToList();
        // Each block starts with the end of the one before, so a name across the border, with a character on each side, is seen whole.
        var overlap = wanted.Count == 0 ? 0 : wanted.Max(w => w.Bytes.Length + 2 * w.Width);
        var buffer = new byte[Math.Max(blockSize, 2 * overlap + 1)];
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var kept = 0;
        var first = true;
        while (found.Count < names.Count)
        {
            var read = driver.ReadAtLeast(buffer.AsSpan(kept), buffer.Length - kept, throwOnEndOfStream: false);
            if (read == 0) break;
            var block = buffer.AsSpan(0, kept + read);
            foreach (var (name, bytes, width) in wanted)
                if (!found.Contains(name) && Contains(block, bytes, width, first)) found.Add(name);
            first = false;
            kept = Math.Min(overlap, block.Length);
            block[^kept..].CopyTo(buffer);
        }
        return found;
    }

    /// <summary>The whole string, not the middle or the start of a longer one.</summary>
    private static bool Contains(ReadOnlySpan<byte> block, ReadOnlySpan<byte> name, int width, bool startOfFile)
    {
        for (var from = 0; block[from..].IndexOf(name) is >= 0 and var i; from += i + 1)
        {
            var at = from + i;
            var end = at + name.Length;
            if (end + width > block.Length || block.Slice(end, width).ContainsAnyExcept((byte)0)) continue;
            if (at < width) { if (startOfFile && at == 0) return true; continue; }
            var before = (char)block[at - width];
            if (!(char.IsAsciiLetterOrDigit(before) || before == '_') || width == 2 && block[at - 1] != 0) return true;
        }
        return false;
    }
}
