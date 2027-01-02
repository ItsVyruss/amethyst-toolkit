using System.Text.RegularExpressions;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Vrr;

/// <summary>A display adapter as Windows' device manager knows it.</summary>
/// <param name="DriverKey">The class key its driver reads, such as "{4d36e968-…}\0001".</param>
public sealed record PnpAdapter(string InstanceId, string Name, string DriverKey, uint Bus, uint Device, bool Running);

/// <summary>A graphics card as NVIDIA's driver reports it.</summary>
public sealed record NvapiGpu(string Name, uint Bus, uint Device);

/// <summary>An NVIDIA graphics card and the registry key its driver reads.</summary>
public sealed record VrrGpu(string InstanceId, string Name, string KeyPath, string? DriverVersion, uint Bus, bool ConfirmedByNvapi)
{
    /// <summary>Why this card can't be configured, or null.</summary>
    public string? Problem { get; init; }
    /// <summary>False when Windows has stopped the card. Its old values can still be put back then, but not changed.</summary>
    public bool Running { get; init; } = true;
    public string Location => Bus == uint.MaxValue ? "" : $"PCI bus {Bus}";
    /// <summary>The last part of the key, which tells two cards apart.</summary>
    public string KeyNumber => KeyPath[(KeyPath.LastIndexOf('\\') + 1)..];
}

/// <summary>What the NVIDIA driver says about variable refresh on a display.</summary>
public sealed record NvapiVrr(bool Possible, bool Enabled, bool Requested, bool Active);

public sealed record VrrDisplay(string Name, string? AdapterInstanceId, string Connection, double CurrentHz, int MaxHz)
{
    public int Width { get; init; }
    public int Height { get; init; }
    public bool Primary { get; init; }
    /// <summary>The refresh range from the display's own data. Its maximum isn't always the variable refresh maximum.</summary>
    public int? MinHz { get; init; }
    public string MinHzSource { get; init; } = "";
    /// <summary>Null when the driver didn't answer; that isn't the same as "not supported".</summary>
    public NvapiVrr? Nvidia { get; init; }

    public string VrrText => Nvidia switch
    {
        null => "Not reported by the driver",
        { Active: true } or { Enabled: true } => "Active now",
        { Possible: true } => "Available",
        _ => "Not available",
    };
}

public sealed record AdapterRestart(bool Ok, string Message, bool RebootNeeded = false);

/// <summary>Everything this feature asks of Windows and the driver, so the rest can be tested without either.</summary>
public interface IVrrSystem
{
    IReadOnlyList<PnpAdapter> Adapters();
    /// <summary>Empty when NVIDIA's interface isn't there or doesn't answer.</summary>
    IReadOnlyList<NvapiGpu> NvapiGpus();
    string? NvapiDriverVersion();
    IReadOnlyList<VrrDisplay> Displays();

    bool KeyExists(string path);
    RegistrySnapshot Read(string path, string name);
    void WriteNumber(string path, string name, uint value);
    void Delete(string path, string name);
    void Restore(RegistrySnapshot before);

    /// <summary>The setting names the loaded driver's file contains; null, with a reason, when it can't be told.</summary>
    IReadOnlySet<string>? DriverContains(IReadOnlyCollection<string> names, string driverVersion, out string? problem);

    /// <summary>Stops and starts the adapter. Needs administrator rights, and every screen on it goes black meanwhile.</summary>
    Task<AdapterRestart> RestartAdapterAsync(string instanceId, CancellationToken ct);
    /// <summary>Whether Windows reports the adapter as started and without a problem.</summary>
    bool IsRunning(string instanceId);
    Task Delay(TimeSpan time, CancellationToken ct);
}

/// <summary>Finds the NVIDIA cards and, for each, the one key its settings belong in.</summary>
public static partial class VrrAdapters
{
    private const string ClassPath = @"HKLM\SYSTEM\CurrentControlSet\Control\Class\";

    [GeneratedRegex(@"^HKLM\\SYSTEM\\CurrentControlSet\\Control\\Class\\\{4d36e968-e325-11ce-bfc1-08002be10318\}\\\d{4}$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AdapterKey();

    /// <summary>A display adapter's driver key, exactly, and nothing above or below it.</summary>
    public static bool IsAdapterKey(string path) => AdapterKey().IsMatch(path) && !path.EndsWith('\n');

    private static bool IsNvidia(string id) => id.Contains("VEN_10DE", StringComparison.OrdinalIgnoreCase);

    public static List<VrrGpu> Find(IVrrSystem sys)
    {
        var adapters = sys.Adapters().Where(a => IsNvidia(a.InstanceId)).ToList();
        if (adapters.Count == 0) return [];
        var nvapi = sys.NvapiGpus();
        var running = sys.NvapiDriverVersion();
        return adapters.Select(a => Identify(sys, a, adapters, nvapi, running)).ToList();
    }

    private static VrrGpu Identify(IVrrSystem sys, PnpAdapter a, List<PnpAdapter> all, IReadOnlyList<NvapiGpu> nvapi, string? running)
    {
        // The key number isn't a given: it depends on how many adapters there are and how often drivers were installed.
        // Windows itself says which one belongs to this device; the driver's PCI location confirms it is the same card.
        var key = ClassPath + a.DriverKey;
        var match = nvapi.FirstOrDefault(g => g.Bus == a.Bus && g.Device == a.Device);
        string? version = null, problem = null;
        try
        {
            if (!IsAdapterKey(key)) problem = "Windows doesn't report a driver key for this card. Its driver may not be installed.";
            else if (!sys.KeyExists(key)) problem = "The card's driver key doesn't exist.";
            else if (!IsNvidia(sys.Read(key, "MatchingDeviceId").Data ?? "")) problem = "The driver key belongs to another device.";
            else if (all.Count(x => string.Equals(x.DriverKey, a.DriverKey, StringComparison.OrdinalIgnoreCase)) > 1) problem = "Two cards report the same driver key, so Amethyst can't tell them apart.";
            else if ((version = SystemInfo.SystemInfoService.NvidiaVersionFromWindows(sys.Read(key, "DriverVersion").Data ?? "")) == null) problem = "The driver version couldn't be read.";
            else if (running != null && a.Running && running != version) problem = $"Driver {version} is installed but {running} is still running. Restart the PC first.";
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException) { problem = "The card's driver key can't be read: " + ex.Message; }
        return new(a.InstanceId, match?.Name ?? a.Name, key, version, a.Bus, match != null) { Problem = problem, Running = a.Running };
    }
}
