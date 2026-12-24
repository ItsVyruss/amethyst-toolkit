using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Diagnostics;

public enum HealthLevel { Ok, Info, Warning, Unknown }

public sealed record HealthCheck(string Title, HealthLevel Level, string Detail);

/// <summary>A few facts about the PC worth knowing before changing anything. Each is read directly; there is no overall score.</summary>
public static class HealthChecks
{
    public static List<HealthCheck> Read() => [Drive(), .. OtherDrives(), .. Disk(), Restart(), Protection()];

    private static HealthCheck Drive()
    {
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            return DriveSpace(d.AvailableFreeSpace, d.TotalSize);
        }
        catch (Exception ex) { return new("Free space", HealthLevel.Unknown, ex.Message); }
    }

    public static HealthCheck DriveSpace(long free, long total)
    {
        var percent = total > 0 ? 100.0 * free / total : 0;
        var text = $"{Tweaks.Maintenance.FormatBytes(free)} free ({percent:0}%)";
        // Feature updates need roughly 20 GB.
        return free < 20L << 30 ? new("Free space", HealthLevel.Warning, text + ". Large Windows updates may not install.") : new("Free space", HealthLevel.Ok, text);
    }

    /// <summary>Other drives are only mentioned when they are nearly full.</summary>
    private static List<HealthCheck> OtherDrives()
    {
        var list = new List<HealthCheck>();
        try
        {
            var system = Path.GetPathRoot(Environment.SystemDirectory)!;
            foreach (var d in DriveInfo.GetDrives().Where(d => d is { DriveType: DriveType.Fixed, IsReady: true } && !d.Name.Equals(system, StringComparison.OrdinalIgnoreCase)))
                if (SystemInfo.StorageUse.SpaceWarning(d.AvailableFreeSpace, d.TotalSize, system: false) is { } w)
                    list.Add(new("Drive " + d.Name[..2], HealthLevel.Warning, $"{Tweaks.Maintenance.FormatBytes(d.AvailableFreeSpace)} free. {w}"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Drive space: " + ex.Message); }
        return list;
    }

    /// <summary>The disk Windows is on. Left out when it doesn't report its health; the Storage page says why.</summary>
    private static List<HealthCheck> Disk()
    {
        try
        {
            return SystemInfo.StorageDevices.SystemDisk() is { Health: not SystemInfo.DiskHealth.Unknown } d
                ? [new("System disk", d.Health == SystemInfo.DiskHealth.Good ? HealthLevel.Ok : HealthLevel.Warning, d.HealthDetail)] : [];
        }
        catch (Exception ex) { Log.Warn("Disk health: " + ex.Message); return []; }
    }

    private static HealthCheck Restart()
    {
        try
        {
            var why = PendingRestart.Reasons();
            return why.Count > 0 ? new("Restart", HealthLevel.Warning, $"Windows is waiting for a restart {string.Join(" and ", why)}.") : new("Restart", HealthLevel.Ok, "None pending");
        }
        catch (Exception ex) { return new("Restart", HealthLevel.Unknown, ex.Message); }
    }

    private static HealthCheck Protection()
    {
        try
        {
            using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\SystemRestore");
            return k?.GetValue("RPSessionInterval") is int and not 0
                ? new("System Protection", HealthLevel.Ok, "On, so restore points can be made")
                : new("System Protection", HealthLevel.Info, "Off. Amethyst's own backups work without it, but Windows can't make restore points.");
        }
        catch (Exception ex) { return new("System Protection", HealthLevel.Unknown, ex.Message); }
    }
}
