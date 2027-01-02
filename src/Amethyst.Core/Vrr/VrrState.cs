using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Vrr;

/// <summary>Everything the page shows about one card. Reading it changes nothing but the note of which driver was last seen.</summary>
public sealed record VrrGpuState(VrrGpu Gpu, VrrCompatibility Compatibility, IReadOnlyDictionary<string, VrrStored> Values, IReadOnlyList<VrrDisplay> Displays)
{
    public IReadOnlyList<VrrTracked> Tracked { get; init; } = [];
    public bool RestartPending { get; init; }
    public string? PreviousDriver { get; init; }

    public bool CanChange => Gpu.Problem == null && Gpu.Running && Compatibility.Recognised > 0;
}

public sealed record VrrState(IReadOnlyList<VrrGpuState> Gpus, IReadOnlyList<VrrDisplay> OtherDisplays, IReadOnlyList<VrrRun> Runs, string? HistoryProblem = null)
{
    public static VrrState Load(IVrrSystem sys)
    {
        var gpus = VrrAdapters.Find(sys);
        if (gpus.Count == 0) return new([], [], []);
        var displays = sys.Displays();
        string? historyProblem = null;
        List<VrrRun> runs = [];
        try { runs = VrrStore.All(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { historyProblem = ex.Message; }
        var booted = Bios.BiosStore.BootTime;
        bool On(VrrDisplay d, VrrGpu g) => string.Equals(d.AdapterInstanceId, g.InstanceId, StringComparison.OrdinalIgnoreCase);
        var states = gpus.Select(g =>
        {
            var values = Values(sys, g);
            string? previous = null;
            if (g.DriverVersion != null)
                try { previous = VrrStore.PreviousDriver(g.InstanceId, g.DriverVersion); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("G-SYNC driver note: " + ex.Message); }
            return new VrrGpuState(g, Compatibility(sys, g), values, displays.Where(d => On(d, g)).ToList())
            {
                Tracked = VrrHistory.Tracked(runs, g.InstanceId, values),
                RestartPending = VrrHistory.RestartPending(runs, g.InstanceId, booted),
                PreviousDriver = previous,
            };
        }).ToList();
        return new(states, displays.Where(d => !gpus.Any(g => On(d, g))).ToList(), runs, historyProblem);
    }

    public static VrrCompatibility Compatibility(IVrrSystem sys, VrrGpu gpu)
    {
        if (gpu.DriverVersion == null) return VrrCompatibility.Evaluate(null, null);
        var found = sys.DriverContains(VrrCatalog.ValueNames, gpu.DriverVersion, out var problem);
        return VrrCompatibility.Evaluate(gpu.DriverVersion, found, problem);
    }

    public static Dictionary<string, VrrStored> Values(IVrrSystem sys, VrrGpu gpu)
    {
        var values = new Dictionary<string, VrrStored>(StringComparer.OrdinalIgnoreCase);
        if (!VrrAdapters.IsAdapterKey(gpu.KeyPath)) return values;
        foreach (var name in VrrCatalog.ValueNames)
            try { values[name] = VrrStored.From(sys.Read(gpu.KeyPath, name)); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                Log.Warn($"G-SYNC: {name} can't be read: {ex.Message}");
                values[name] = new(null, Foreign: true); // not known, so not to be changed
            }
        return values;
    }
}
