using Microsoft.Win32;

namespace Amethyst.Core.Infrastructure;

public static class WindowsVersion
{
    private const string Key = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";

    public static int Build => Environment.OSVersion.Version.Build;

    public static int Ubr => (Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key)?.GetValue("UBR") as int?) ?? 0;

    public static bool IsWindows11 => Build >= 22000;

    public static string DisplayVersion =>
        Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key)?.GetValue("DisplayVersion") as string
        ?? Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key)?.GetValue("ReleaseId") as string
        ?? "";

    public static string Edition => Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key)?.GetValue("EditionID") as string ?? "";

    /// <summary>ProductName still says "Windows 10" on Windows 11, so derive the name from the build.</summary>
    public static string ProductName
    {
        get
        {
            var name = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(Key)?.GetValue("ProductName") as string ?? "Windows";
            return IsWindows11 ? name.Replace("Windows 10", "Windows 11") : name;
        }
    }

    public static string Summary => $"{ProductName} {DisplayVersion} (build {Build}.{Ubr})".Replace("  ", " ");
}
