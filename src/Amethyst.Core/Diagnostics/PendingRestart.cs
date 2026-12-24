
namespace Amethyst.Core.Diagnostics;

/// <summary>
/// Whether Windows itself is waiting for a restart, and why. Files queued for replacement (PendingFileRenameOperations)
/// aren't counted: browsers and drivers queue some all the time, so that would nearly always say yes.
/// </summary>
public static class PendingRestart
{
    public static List<string> Reasons() => Reasons(Exists, Name);

    internal static List<string> Reasons(Func<string, bool> exists, Func<string, string?> computerName)
    {
        var list = new List<string>();
        if (exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate\Auto Update\RebootRequired")) list.Add("to finish an update");
        if (exists(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending")) list.Add("to finish adding or repairing Windows components");
        if (computerName("ActiveComputerName") is { } now && computerName("ComputerName") is { } next && !now.Equals(next, StringComparison.OrdinalIgnoreCase)) list.Add("to use its new computer name");
        return list;
    }

    private static bool Exists(string key)
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
        return k != null;
    }

    private static string? Name(string which)
    {
        using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\ComputerName\" + which);
        return k?.GetValue("ComputerName") as string;
    }
}
