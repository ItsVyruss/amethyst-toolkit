using Amethyst.Core.Infrastructure;
using Microsoft.Win32;

namespace Amethyst.Core.Startup;

public sealed record StartupEntry(string Name, string Command, string Source, bool Enabled, bool MachineWide, string ApprovedKey, string ApprovedValue)
{
    public bool RequiresAdmin => MachineWide;
}

/// <summary>
/// Lists and toggles startup programs the same way Task Manager does: entries are never deleted, only marked
/// enabled/disabled in Explorer's StartupApproved keys. That keeps every change reversible.
/// </summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        AddRunKey(list, Microsoft.Win32.Registry.CurrentUser, RunKey, "Run", "Registry (current user)", false);
        AddRunKey(list, Microsoft.Win32.Registry.LocalMachine, RunKey, "Run", "Registry (all users)", true);
        AddRunKey(list, Microsoft.Win32.Registry.LocalMachine, Run32Key, "Run32", "Registry (all users, 32-bit)", true);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), Microsoft.Win32.Registry.CurrentUser, "Startup folder (current user)", false);
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), Microsoft.Win32.Registry.LocalMachine, "Startup folder (all users)", true);
        return list.OrderBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static void AddRunKey(List<StartupEntry> list, RegistryKey root, string path, string approvedSub, string source, bool machine)
    {
        using var key = root.OpenSubKey(path);
        if (key == null) return;
        foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
        {
            var cmd = key.GetValue(name)?.ToString() ?? "";
            list.Add(new(name, cmd, source, IsEnabled(root, approvedSub, name), machine, $@"{(machine ? "HKLM" : "HKCU")}\{Approved}\{approvedSub}", name));
        }
    }

    private static void AddFolder(List<StartupEntry> list, string folder, RegistryKey root, string source, bool machine)
    {
        if (!Directory.Exists(folder)) return;
        foreach (var file in Directory.EnumerateFiles(folder).Where(f => !f.EndsWith("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            var fileName = Path.GetFileName(file);
            list.Add(new(Path.GetFileNameWithoutExtension(file), file, source, IsEnabled(root, "StartupFolder", fileName), machine,
                $@"{(machine ? "HKLM" : "HKCU")}\{Approved}\StartupFolder", fileName));
        }
    }

    private static bool IsEnabled(RegistryKey root, string approvedSub, string valueName)
    {
        using var key = root.OpenSubKey($@"{Approved}\{approvedSub}");
        return key?.GetValue(valueName) is not byte[] data || data.Length == 0 || IsEnabledFlag(data[0]);
    }

    /// <summary>Even first bytes (02, 06) mean enabled; odd (03, 07) mean disabled.</summary>
    public static bool IsEnabledFlag(byte b) => (b & 1) == 0;

    public static byte[] BuildApprovedValue(bool enabled, DateTime? now = null)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)0x02 : (byte)0x03;
        if (!enabled) BitConverter.GetBytes((now ?? DateTime.UtcNow).ToFileTimeUtc()).CopyTo(data, 4);
        return data;
    }

    public static void SetEnabled(StartupEntry entry, bool enabled)
    {
        ReadOnlySession.Guard("write to the registry");
        var machine = entry.ApprovedKey.StartsWith("HKLM", StringComparison.OrdinalIgnoreCase);
        var root = machine ? Microsoft.Win32.Registry.LocalMachine : Microsoft.Win32.Registry.CurrentUser;
        var sub = entry.ApprovedKey[5..];
        using var key = root.CreateSubKey(sub, writable: true);
        key.SetValue(entry.ApprovedValue, BuildApprovedValue(enabled), RegistryValueKind.Binary);
        OperationHistory.Add("Startup", $"{(enabled ? "Enabled" : "Disabled")} {entry.Name}", OperationOutcome.Success);
    }
}
