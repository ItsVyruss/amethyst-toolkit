using System.Globalization;
using Amethyst.Core.Infrastructure;
using Microsoft.Win32;

namespace Amethyst.Core.SystemInfo;

/// <param name="Bytes">As the installer estimated it; null when it didn't say.</param>
public sealed record InstalledApp(string Name, string Version, string Publisher, DateTime? Installed, long? Bytes, string Location, bool PerUser);

/// <summary>Desktop programs that registered an uninstaller, as listed by Windows. Read-only; Windows' own page uninstalls.</summary>
public static class InstalledApps
{
    private const string Key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<InstalledApp> List()
    {
        var all = new List<InstalledApp>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Default) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var list = root.OpenSubKey(Key);
            foreach (var name in list?.GetSubKeyNames() ?? [])
            {
                try
                {
                    using var k = list!.OpenSubKey(name);
                    if (k != null && Read(k.GetValue, hive == RegistryHive.CurrentUser) is { } app) all.Add(app);
                }
                catch (Exception ex) { Log.Warn($"Installed app {name}: {ex.Message}"); }
            }
        }
        return all.DistinctBy(a => (a.Name.ToLowerInvariant(), a.Version)).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Null for updates, parts of another program and entries Windows itself hides.</summary>
    internal static InstalledApp? Read(Func<string, object?> value, bool perUser)
    {
        string Text(string name) => (value(name) as string ?? "").Trim();
        if (Text("DisplayName") is not { Length: > 0 } title || value("SystemComponent") is 1 || Text("ParentKeyName").Length > 0 || Text("ReleaseType").Length > 0) return null;
        return new(title, Text("DisplayVersion"), Text("Publisher"), ParseDate(Text("InstallDate")), value("EstimatedSize") is int kb and > 0 ? (long)kb << 10 : null, Text("InstallLocation").Trim('"'), perUser);
    }

    internal static DateTime? ParseDate(string s) =>
        DateTime.TryParseExact(s, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) && d.Year > 1990 && d <= DateTime.Now.AddDays(1) ? d : null;
}
