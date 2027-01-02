using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Vrr;

public enum VrrRunKind { Change, Restore, Restart }

public enum VrrEntryStatus { Pending, Applied, AlreadySet, Failed, RolledBack }

public enum VrrRestartState { NotAsked, Pending, Done, RebootNeeded, Failed }

public sealed class VrrRunEntry
{
    public string Name { get; set; } = "";
    public uint? From { get; set; }
    public uint? To { get; set; }
    public VrrEntryStatus Status { get; set; }
    public string? Message { get; set; }
}

/// <summary>One change, with every managed value as it was before. Doubles as the backup it can be restored from.</summary>
public sealed class VrrRun
{
    public string Id { get; set; } = "";
    public VrrRunKind Kind { get; set; }
    public string Title { get; set; } = "";
    public string GpuInstanceId { get; set; } = "";
    public string GpuName { get; set; } = "";
    public string KeyPath { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;
    /// <summary>Null when Amethyst or Windows stopped in between. The originals are still here.</summary>
    public DateTime? Finished { get; set; }
    public List<RegistrySnapshot> Before { get; set; } = [];
    public List<VrrRunEntry> Entries { get; set; } = [];
    public VrrRestartState Restart { get; set; }
    public string? RestartMessage { get; set; }

    public int Applied => Entries.Count(e => e.Status == VrrEntryStatus.Applied);
}

/// <summary>The driver each card was last seen with, to notice an update.</summary>
public sealed class VrrSeen
{
    public Dictionary<string, string> Drivers { get; set; } = [];
}

/// <summary>
/// Backups and change history in the data folder's "gsync" folder: one file per change, written before the first registry
/// write and never replaced by a later change.
/// </summary>
public static class VrrStore
{
    public static string Folder => AppPaths.Sub("gsync");
    private static string RunsFolder => AppPaths.Sub("gsync", "backups");
    private static string SeenFile => Path.Combine(Folder, "drivers.json");

    public static string NewId() => $"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}";

    private static string PathFor(string id) =>
        id.Length is > 0 and < 64 && id.All(c => char.IsAsciiLetterOrDigit(c) || c == '-') ? Path.Combine(RunsFolder, id + ".json") : throw new ArgumentException("Invalid backup id.");

    public static void Save(VrrRun run) => Json.Save(PathFor(run.Id), run);

    public static VrrRun? Load(string id) => Json.LoadStored<VrrRun>(PathFor(id));

    /// <summary>Newest first.</summary>
    public static List<VrrRun> All() => Directory.Exists(RunsFolder)
        ? Directory.EnumerateFiles(RunsFolder, "*.json").Select(Json.Load<VrrRun>).OfType<VrrRun>().OrderByDescending(r => r.Started).ToList()
        : [];

    /// <summary>The driver this card had when its driver was last looked at, if that was another one. Remembers a card seen for the first time.</summary>
    public static string? PreviousDriver(string instanceId, string version)
    {
        using var hold = Json.Hold(SeenFile);
        var seen = Json.LoadStored<VrrSeen>(SeenFile) ?? new();
        if (seen.Drivers.TryGetValue(instanceId, out var before)) return before == version ? null : before;
        seen.Drivers[instanceId] = version;
        Json.Save(SeenFile, seen);
        return null;
    }

    public static void AcknowledgeDriver(string instanceId, string version)
    {
        using var hold = Json.Hold(SeenFile);
        var seen = Json.LoadStored<VrrSeen>(SeenFile) ?? new();
        seen.Drivers[instanceId] = version;
        Json.Save(SeenFile, seen);
    }
}

/// <summary>A value Amethyst changed: what it was before the first change, what Amethyst last set, and what it is now.</summary>
public sealed record VrrTracked(string Name, uint? Original, uint? LastSet, uint? Now, DateTime When)
{
    public bool InPlace => LastSet == Now;
}

public static class VrrHistory
{
    /// <summary>Each value Amethyst changed on this card, from the earliest record to the latest.</summary>
    public static List<VrrTracked> Tracked(IEnumerable<VrrRun> runs, string instanceId, IReadOnlyDictionary<string, VrrStored> now)
    {
        var found = new Dictionary<string, VrrTracked>(StringComparer.OrdinalIgnoreCase);
        foreach (var run in runs.Where(r => Same(r, instanceId)).OrderBy(r => r.Started))
            foreach (var e in run.Entries.Where(e => e.Status == VrrEntryStatus.Applied && VrrCatalog.IsManaged(e.Name)))
                found[e.Name] = new(e.Name, found.TryGetValue(e.Name, out var t) ? t.Original : e.From, e.To, now.GetValueOrDefault(e.Name)?.Value, run.Started);
        return found.Values.ToList();
    }

    /// <summary>Values are written, but the driver only reads them when it starts, and it hasn't since.</summary>
    public static bool RestartPending(IEnumerable<VrrRun> runs, string instanceId, DateTime windowsStarted)
    {
        foreach (var r in runs.Where(r => Same(r, instanceId) && r.Started > windowsStarted).OrderByDescending(r => r.Started))
        {
            if (r.Restart == VrrRestartState.Done) return false;
            if (r.Applied > 0 || r.Restart is VrrRestartState.RebootNeeded) return true;
        }
        return false;
    }

    private static bool Same(VrrRun r, string instanceId) => string.Equals(r.GpuInstanceId, instanceId, StringComparison.OrdinalIgnoreCase);
}
