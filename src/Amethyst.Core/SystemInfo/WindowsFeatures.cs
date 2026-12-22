using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.SystemInfo;

public enum FeatureState { On, Off, Removed, Unknown }

/// <summary>An optional Windows component. <see cref="About"/> is empty for ones Amethyst has nothing to say about.</summary>
public sealed record WindowsFeature(string Name, string Title, string About, FeatureState State);

public sealed record VirtualizationInfo(bool FirmwareEnabled, bool HypervisorRunning, bool? MemoryIntegrity, bool? VbsConfigured);

/// <summary>Which optional components and virtualization features are on. Read-only: Windows' own dialog changes them.</summary>
public static class WindowsFeatures
{
    /// <summary>The ones people look for, in the order they are shown.</summary>
    private static readonly (string Name, string Title, string About)[] Known =
    [
        ("Microsoft-Hyper-V-All", "Hyper-V", "Runs virtual machines. Not offered by Home editions."),
        ("VirtualMachinePlatform", "Virtual Machine Platform", "Needed by WSL 2 and other virtual machine software."),
        ("HypervisorPlatform", "Windows Hypervisor Platform", "Lets VirtualBox, VMware and emulators run next to Hyper-V."),
        ("Microsoft-Windows-Subsystem-Linux", "Windows Subsystem for Linux", "Runs Linux programs. Newer versions come from the Microsoft Store and may work without this one."),
        ("Containers-DisposableClientVM", "Windows Sandbox", "A throwaway copy of Windows for trying programs. Not offered by Home editions."),
        ("Containers", "Containers", "Windows containers, used by Docker."),
        ("NetFx3", ".NET Framework 3.5", "Older programs ask for it."),
        ("SMB1Protocol", "SMB 1.0 file sharing", "Obsolete and insecure. Leave it off unless an old device needs it."),
        ("TelnetClient", "Telnet client", "Unencrypted remote terminal."),
        ("DirectPlay", "DirectPlay", "Networking for some games from before 2008."),
        ("WindowsMediaPlayer", "Windows Media Player Legacy", "The old media player."),
        ("Printing-PrintToPDFServices-Features", "Microsoft Print to PDF", "The PDF printer."),
    ];

    public static VirtualizationInfo Virtualization()
    {
        static bool? Flag(string key, string name)
        {
            try
            {
                using var k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(key);
                return k?.GetValue(name) is int v ? v != 0 : null;
            }
            catch (Exception ex) { Log.Warn($"{key}: {ex.Message}"); return null; }
        }
        const string guard = @"SYSTEM\CurrentControlSet\Control\DeviceGuard";
        var hypervisor = X86Base.IsSupported && (X86Base.CpuId(1, 0).Ecx & (1 << 31)) != 0;
        // While a hypervisor runs, Windows itself is a guest and no longer sees the firmware switch, which has to be on.
        return new(hypervisor || IsProcessorFeaturePresent(21), hypervisor, Flag(guard + @"\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled"), Flag(guard, "EnableVirtualizationBasedSecurity"));
    }

    /// <summary>Asks Windows for every optional component, through PowerShell because the answer needs no administrator rights there.</summary>
    public static async Task<List<WindowsFeature>> ListAsync(CancellationToken ct = default)
    {
        var r = await ProcessRunner.PowerShellAsync("Get-CimInstance Win32_OptionalFeature | Select-Object Name,Caption,InstallState | ConvertTo-Json -Compress", TimeSpan.FromSeconds(60), ct);
        if (!r.Ok) throw new InvalidOperationException("Windows didn't list its features: " + r.Combined);
        return Parse(r.Output);
    }

    internal static List<WindowsFeature> Parse(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var states = new Dictionary<string, (string Caption, FeatureState State)>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : [doc.RootElement])
        {
            if (e.GetProperty("Name").GetString() is not { Length: > 0 } name) continue;
            var state = e.GetProperty("InstallState") is { ValueKind: JsonValueKind.Number } n ? n.GetInt32() switch { 1 => FeatureState.On, 2 => FeatureState.Off, 3 => FeatureState.Removed, _ => FeatureState.Unknown } : FeatureState.Unknown;
            states[name] = (e.GetProperty("Caption").GetString() is { Length: > 0 } c ? c : name, state);
        }
        var known = Known.Where(k => states.ContainsKey(k.Name)).Select(k => new WindowsFeature(k.Name, k.Title, k.About, states[k.Name].State));
        return [.. known, .. states.Where(s => Known.All(k => !k.Name.Equals(s.Key, StringComparison.OrdinalIgnoreCase))).OrderBy(s => s.Value.Caption, StringComparer.CurrentCultureIgnoreCase)
            .Select(s => new WindowsFeature(s.Key, s.Value.Caption, "", s.Value.State))];
    }

    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsProcessorFeaturePresent(uint feature);
}
