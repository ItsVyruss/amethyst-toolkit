using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.SystemInfo;

/// <param name="ActionId">The maintenance action or tool that clears it, or null when Amethyst only shows the size.</param>
/// <param name="Suggest">Safe to clear and worth pointing out when it is large. Never set for caches whose loss is felt.</param>
public sealed record StoragePlace(string Id, string Title, string About, string? ActionId, bool Suggest, Func<IEnumerable<string>> Paths);

/// <param name="Complete">False when some of it couldn't be opened, so the size is a minimum.</param>
public sealed record StorageSize(long Bytes, long Files, bool Complete);

/// <summary>
/// How much space temporary files and caches take. Measuring only lists files: nothing here deletes anything.
/// Clearing goes through the maintenance actions, which describe what they do and ask first.
/// </summary>
public static class StorageUse
{
    private static string Local(string path) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), path);
    private static string LocalLow(string path) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "AppData", "LocalLow", path);
    private static string Windows(string path) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), path);

    public static IReadOnlyList<StoragePlace> Places { get; } =
    [
        new("user-temp", "Your temporary files", "Left behind by programs and installers. Files in use are skipped when you clear it.", "maintenance.user-temp", true, () => [Path.GetTempPath()]),
        new("windows-temp", "Windows temporary files", "Shared by Windows and services.", "maintenance.windows-temp", true, () => [Windows("Temp")]),
        new("recycle-bin", "Recycle Bin", "Files you deleted. Look inside first: emptying it is permanent.", "maintenance.recycle-bin", true, () => []),
        new("update-downloads", "Windows Update downloads", "Installers for updates. Windows downloads what it still needs again.", "maintenance.update-cache", true, () => [Windows(@"SoftwareDistribution\Download")]),
        new("delivery-optimization", "Delivery Optimization cache", "Update files kept to share with other PCs. Windows trims it by itself.", "maintenance.delivery-optimization-cache", true,
            () => [Windows(@"ServiceProfiles\NetworkService\AppData\Local\Microsoft\Windows\DeliveryOptimization\Cache")]),
        new("shader-cache", "Shader caches", "Compiled graphics code from DirectX and your graphics driver. Leave it alone: clearing it makes games stutter until it is rebuilt. Worth doing only when a game shows graphics errors, with Disk Cleanup.", "tool:disk-cleanup", false,
            () => [Local("D3DSCache"), Local(@"NVIDIA\DXCache"), Local(@"NVIDIA\GLCache"), LocalLow(@"NVIDIA\PerDriverVersion"), Local(@"AMD\DxCache"), Local(@"AMD\DxcCache"), Local(@"AMD\VkCache"), Local(@"AMD\GLCache"), LocalLow(@"Intel\ShaderCache")]),
        new("crash-dumps", "Crash dumps and error reports", "Useful while you are looking into a crash, otherwise not needed. Disk Cleanup removes them.", "tool:disk-cleanup", true,
            () => [Local("CrashDumps"), Windows("Minidump"), Windows("MEMORY.DMP"), Local(@"Microsoft\Windows\WER"), Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER")]),
        new("windows-old", "Previous Windows installation", "Lets you go back to the version before an upgrade. Windows deletes it after about ten days; Disk Cleanup can do it sooner.", "tool:disk-cleanup", false,
            () => [Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, "Windows.old")]),
    ];

    /// <summary>Sizes a place. Links to other folders are not followed, so nothing is counted twice or outside it.</summary>
    public static StorageSize Measure(StoragePlace place, CancellationToken ct = default)
    {
        if (place.Id == "recycle-bin") return RecycleBin();
        long bytes = 0, files = 0;
        var complete = true;
        foreach (var path in place.Paths().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var r = MeasurePath(path, ct);
            bytes += r.Bytes; files += r.Files; complete &= r.Complete;
        }
        return new(bytes, files, complete);
    }

    internal static StorageSize MeasurePath(string path, CancellationToken ct = default)
    {
        long bytes = 0, files = 0;
        var complete = true;
        try { if (new FileInfo(path) is { Exists: true } single) return new(single.Length, 1, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return new(0, 0, false); }
        var folders = new Stack<string>([path]);
        while (folders.TryPop(out var folder))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var e in new DirectoryInfo(folder).EnumerateFileSystemInfos())
                {
                    if ((e.Attributes & FileAttributes.ReparsePoint) != 0 && e is DirectoryInfo) continue;
                    if (e is DirectoryInfo) folders.Push(e.FullName);
                    else { try { bytes += ((FileInfo)e).Length; files++; } catch (FileNotFoundException) { } }
                }
            }
            catch (DirectoryNotFoundException) { } // not on this PC, or deleted meanwhile
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { complete = false; }
        }
        return new(bytes, files, complete);
    }

    // The packing differs between 32 and 64-bit Windows; Amethyst is 64-bit only.
    [StructLayout(LayoutKind.Sequential)]
    private struct RecycleInfo { public int Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref RecycleInfo info);

    private static StorageSize RecycleBin()
    {
        var info = new RecycleInfo { Size = Marshal.SizeOf<RecycleInfo>() };
        return SHQueryRecycleBinW(null, ref info) == 0 ? new(info.Bytes, info.Items, true) : new(0, 0, false);
    }

    public const long WorthClearing = 1L << 30;

    /// <summary>Worth a mention: safe to clear, and at least 1 GB.</summary>
    public static bool Recommended(StoragePlace place, StorageSize size) => place.Suggest && size.Bytes >= WorthClearing;

    /// <summary>Why a drive is short of space, or null when it isn't.</summary>
    public static string? SpaceWarning(long free, long total, bool system)
    {
        if (total <= 0) return null;
        // Feature updates need roughly 20 GB; other drives only matter when they are nearly full.
        if (system && free < 20L << 30) return "Large Windows updates may not install.";
        return !system && free < total / 20 && free < 50L << 30 ? "Nearly full." : null;
    }
}
