using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;
using Amethyst.Core.Power;
using Amethyst.Core.Registry;
using Amethyst.Core.SystemInfo;

namespace Amethyst.Core.Checkup;

/// <summary>Windows wouldn't say. The message is shown as the reason a setting is "Unable to verify".</summary>
public sealed class UnreadableException(string reason) : Exception(reason);

/// <summary>
/// Everything a check may read, and nothing it could change. The real one asks Windows; tests answer for a made-up PC.
/// A method throws <see cref="UnreadableException"/> when there is no answer: never a guess.
/// </summary>
public interface ISystemReader
{
    int Build { get; }
    HardwareProfile Hardware { get; }
    RegistrySnapshot Value(string path, string name);
    bool KeyExists(string path);
    IReadOnlyList<string> SubKeys(string path);
    /// <summary>Whether the key or anything under it holds a value.</summary>
    bool HasValues(string path);
    /// <summary>True when enabled, false when disabled, null when there is no such task.</summary>
    bool? TaskEnabled(string path);
    /// <summary>Full paths of the tasks in a folder.</summary>
    IReadOnlyList<string> TasksIn(string folder);
    /// <summary>True when on, false when off or removed, null when this Windows doesn't have it.</summary>
    bool? Feature(string name);
    Guid? ActivePlan { get; }
    bool PlanExists(Guid plan);
    /// <summary>A setting of the active power plan; null when this PC doesn't have it.</summary>
    uint? PowerValue(Guid subgroup, Guid setting, bool battery);
    NetworkSnapshot Network { get; }
    /// <summary>Whether a Store app is installed for the signed-in user, by package name or family name; may end in *.</summary>
    bool PackageInstalled(string pattern, bool family);
    bool PathExists(string path);
}

/// <summary>Reads this PC. Lists are read once, when first needed, and kept for the life of the object: make a new one per scan.</summary>
public sealed class WindowsReader(RegistryAccess? registry = null) : ISystemReader
{
    private readonly RegistryAccess _registry = registry ?? new RegistryAccess();
    private readonly Lazy<HardwareProfile> _hardware = new(HardwareProfile.Detect);
    private readonly Lazy<Dictionary<string, bool>> _tasks = new(() =>
    {
        try { return ScheduledTasks.List().GroupBy(t => t.Folder + t.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Enabled, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) { throw new UnreadableException("The Task Scheduler didn't answer: " + ex.Message); }
    });
    private readonly Lazy<Dictionary<string, FeatureState>> _features = new(() =>
    {
        try { return Task.Run(() => WindowsFeatures.ListAsync()).GetAwaiter().GetResult().ToDictionary(f => f.Name, f => f.State, StringComparer.OrdinalIgnoreCase); }
        catch (Exception ex) { throw new UnreadableException("Windows didn't list its optional features: " + ex.Message); }
    });
    private readonly Lazy<NetworkSnapshot> _network = new(() =>
    {
        try { return Task.Run(() => WindowsNetworkSystem.Instance.ReadAsync(CancellationToken.None)).GetAwaiter().GetResult(); }
        catch (Exception ex) { throw new UnreadableException("The network configuration couldn't be read: " + ex.Message); }
    });
    private readonly Lazy<List<string>> _packages = new(() =>
    {
        using var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\Repository\Packages")
                      ?? throw new UnreadableException("Windows' list of installed Store apps isn't readable");
        return [.. k.GetSubKeyNames()];
    });
    private readonly ConcurrentDictionary<Guid, bool> _plans = new();

    public int Build => WindowsVersion.Build;
    public HardwareProfile Hardware => _hardware.Value;

    /// <summary>Starts the slow lists side by side, so checks that need them later don't wait for each in turn.</summary>
    public void Warm()
    {
        foreach (var start in new Action[] { () => _ = _tasks.Value, () => _ = _features.Value, () => _ = _network.Value, () => _ = _hardware.Value })
            _ = Task.Run(() => { try { start(); } catch (UnreadableException) { /* the check that needs it says so */ } });
    }

    public RegistrySnapshot Value(string path, string name) => Guard(path, () => _registry.Read(path, name));
    public bool KeyExists(string path) => Guard(path, () => _registry.KeyExists(path));
    public IReadOnlyList<string> SubKeys(string path) => Guard(path, () => _registry.SubKeyNames(path));

    public bool HasValues(string path) => Guard(path, () => _registry.HasValues(path));

    private static T Guard<T>(string path, Func<T> read)
    {
        try { return read(); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { throw new UnreadableException("Windows doesn't let this account read " + path); }
        catch (IOException ex) { throw new UnreadableException($"{path}: {ex.Message}"); }
    }

    private const string TaskTree = @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule\TaskCache\Tree";

    public bool? TaskEnabled(string path)
    {
        if (_tasks.Value.TryGetValue(path, out var on)) return on;
        // Tasks that belong to administrators only are left out of the list. Say that instead of "not there".
        var there = true;
        try { there = _registry.KeyExists(TaskTree + path); }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException) { /* there, and closed to this account */ }
        return there ? throw new UnreadableException("Only administrators may see this scheduled task") : null;
    }

    public IReadOnlyList<string> TasksIn(string folder) => _tasks.Value.Keys.Where(k => k.StartsWith(folder, StringComparison.OrdinalIgnoreCase)).ToList();

    public bool? Feature(string name) => _features.Value.TryGetValue(name, out var s)
        ? s switch { FeatureState.On => true, FeatureState.Off or FeatureState.Removed => false, _ => throw new UnreadableException("Windows doesn't say whether this feature is on") } : null;

    public Guid? ActivePlan => PowerService.ActivePlan()?.Id;

    public bool PlanExists(Guid plan) => _plans.GetOrAdd(plan, p => KeyExists($@"HKLM\SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes\{p}"));

    [DllImport("powrprof.dll")] private static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] private static extern uint PowerReadDCValueIndex(IntPtr root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);

    public uint? PowerValue(Guid subgroup, Guid setting, bool battery)
    {
        var plan = ActivePlan ?? throw new UnreadableException("Windows doesn't say which power plan is active");
        var error = battery ? PowerReadDCValueIndex(IntPtr.Zero, ref plan, ref subgroup, ref setting, out var v) : PowerReadACValueIndex(IntPtr.Zero, ref plan, ref subgroup, ref setting, out v);
        return error == 0 ? v : null;
    }

    public NetworkSnapshot Network => _network.Value;

    public bool PackageInstalled(string pattern, bool family) => _packages.Value.Any(p => MatchesPackage(p, pattern, family));

    /// <summary>A package's full name is Name_Version_Architecture_Resource_PublisherId; its family is Name_PublisherId.</summary>
    internal static bool MatchesPackage(string fullName, string pattern, bool family)
    {
        var parts = fullName.Split('_');
        if (parts.Length < 5) return false;
        var name = family ? parts[0] + "_" + parts[^1] : parts[0];
        return pattern.EndsWith('*') ? name.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase) : name.Equals(pattern, StringComparison.OrdinalIgnoreCase);
    }

    public bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);
}
