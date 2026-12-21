using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Diagnostics;

public enum HealthLevel { Ok, Info, Warning, Unknown }

public sealed record HealthCheck(string Title, HealthLevel Level, string Detail);

/// <summary>A few facts about the PC worth knowing before changing anything. Each is read directly; there is no overall score.</summary>
public static class HealthChecks
{
    public static List<HealthCheck> Read() => [Drive(), Restart(), Protection()];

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

    private static HealthCheck Restart()
    {
        try
        {
            var pending = Exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")
                          || Exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending");
            return pending ? new("Restart", HealthLevel.Warning, "Windows is waiting for a restart to finish an update.") : new("Restart", HealthLevel.Ok, "None pending");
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

    private static bool Exists(string key)
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
        return k != null;
    }
}
