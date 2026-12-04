using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Tweaks;

/// <summary>Maintenance operations implemented in code rather than by calling a program.</summary>
public static class Maintenance
{
    public static readonly HashSet<string> Builtins = ["cleanUserTemp", "cleanWindowsTemp", "emptyRecycleBin", "clearUpdateDownloads"];

    public static async Task<string> RunBuiltinAsync(string name, CancellationToken ct) => name switch
    {
        "cleanUserTemp" => Report(DeleteContents(Path.GetTempPath())),
        "cleanWindowsTemp" => Report(DeleteContents(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp"))),
        "emptyRecycleBin" => EmptyRecycleBin(),
        "clearUpdateDownloads" => await ClearUpdateDownloadsAsync(ct),
        _ => throw new NotSupportedException($"Unknown builtin '{name}'"),
    };

    public sealed record CleanResult(long Bytes, int Files, int Skipped);

    private static string Report(CleanResult r) =>
        $"Freed {FormatBytes(r.Bytes)} ({r.Files} files)." + (r.Skipped > 0 ? $" {r.Skipped} in-use files were left alone." : "");

    /// <summary>Deletes what it can inside a folder; files in use are skipped, never forced.</summary>
    public static CleanResult DeleteContents(string folder)
    {
        long bytes = 0; int files = 0, skipped = 0;
        if (!Directory.Exists(folder)) return new(0, 0, 0);
        var dir = new DirectoryInfo(folder);
        foreach (var file in dir.EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            try
            {
                var len = file.Length;
                if (file.IsReadOnly) file.IsReadOnly = false;
                file.Delete();
                bytes += len; files++;
            }
            catch { skipped++; }
        }
        foreach (var sub in dir.EnumerateDirectories("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint })
                     .OrderByDescending(d => d.FullName.Length))
        {
            try { if (!sub.EnumerateFileSystemInfos().Any()) sub.Delete(); } catch { /* in use */ }
        }
        return new(bytes, files, skipped);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBin(IntPtr hwnd, string? pszRootPath, uint dwFlags);

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct SHQUERYRBINFO { public int cbSize; public long i64Size; public long i64NumItems; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBin(string? pszRootPath, ref SHQUERYRBINFO info);

    private static string EmptyRecycleBin()
    {
        var info = new SHQUERYRBINFO { cbSize = Marshal.SizeOf<SHQUERYRBINFO>() };
        SHQueryRecycleBin(null, ref info);
        if (info.i64NumItems == 0) return "The Recycle Bin was already empty.";
        const uint noConfirm = 0x1, noProgress = 0x2, noSound = 0x4;
        var hr = SHEmptyRecycleBin(IntPtr.Zero, null, noConfirm | noProgress | noSound);
        if (hr != 0) throw new InvalidOperationException($"Windows could not empty the Recycle Bin (0x{hr:X8}).");
        return $"Emptied {info.i64NumItems} items ({FormatBytes(info.i64Size)}).";
    }

    /// <summary>Stops the update services, clears the download cache, and starts them again.</summary>
    private static async Task<string> ClearUpdateDownloadsAsync(CancellationToken ct)
    {
        var services = new[] { "wuauserv", "bits" };
        foreach (var s in services) await ProcessRunner.RunAsync("net.exe", $"stop {s}", TimeSpan.FromMinutes(2), ct: ct);
        try
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "SoftwareDistribution", "Download");
            return Report(DeleteContents(folder));
        }
        finally
        {
            foreach (var s in services) await ProcessRunner.RunAsync("net.exe", $"start {s}", TimeSpan.FromMinutes(2));
        }
    }

    public static string FormatBytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes; var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return $"{v:0.#} {units[i]}";
    }
}
