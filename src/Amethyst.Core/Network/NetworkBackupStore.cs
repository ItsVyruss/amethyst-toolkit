using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Network;

public enum NetRunKind { Change, Profile, Rollback, Restore, Reset }

public enum NetEntryStatus { Pending, Applied, AlreadySet, Unsupported, Failed }

/// <summary>One setting in a run: what it was, what it was set to, when, on which adapter, and whether it worked.</summary>
public sealed class NetChangeRecord
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N")[..10];
    public NetTarget Target { get; set; } = new(NetSettingKind.TcpGlobal, "");
    public string Title { get; set; } = "";
    public string AdapterName { get; set; } = "";
    public string AdapterDescription { get; set; } = "";
    public string? OriginalValue { get; set; }
    public string OriginalDisplay { get; set; } = "";
    public string NewValue { get; set; } = "";
    public string NewDisplay { get; set; } = "";
    public DateTime Time { get; set; } = DateTime.Now;
    public NetEntryStatus Status { get; set; } = NetEntryStatus.Pending;
    public string? Message { get; set; }
    public string? RevertsRunId { get; set; }
    public string? RevertsEntryId { get; set; }
}

/// <summary>A group of changes made together (one Apply click, one profile, one rollback).</summary>
public sealed class NetRun
{
    public string Id { get; set; } = "";
    public NetRunKind Kind { get; set; }
    public string Title { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime? Finished { get; set; }
    public List<NetChangeRecord> Entries { get; set; } = [];
    /// <summary>Free-form notes, such as the addresses in use before a TCP/IP reset.</summary>
    public List<string> Notes { get; set; } = [];

    public int AppliedCount => Entries.Count(e => e.Status == NetEntryStatus.Applied);
}

/// <summary>Everything in an exported backup file.</summary>
public sealed class NetBackupExport
{
    public DateTime Exported { get; set; } = DateTime.Now;
    public string Computer { get; set; } = Environment.MachineName;
    public string Windows { get; set; } = "";
    public string AppVersion { get; set; } = "";
    public NetworkSnapshot? Baseline { get; set; }
    public NetworkSnapshot? Current { get; set; }
    public List<NetRun> Runs { get; set; } = [];
}

/// <summary>
/// Network change history. Each run is its own file, named by time and id, and is never replaced by a later run:
/// rollbacks are new runs that point at what they undo. The first time Amethyst changes anything on the network it
/// also saves the whole configuration as a baseline, which is never overwritten.
/// </summary>
public static class NetworkBackupStore
{
    private static readonly object Gate = new();

    public static string Folder => AppPaths.Sub("network");
    private static string RunsFolder => AppPaths.Sub("network", "runs");
    public static string BaselineFile => Path.Combine(Folder, "baseline.json");

    /// <summary>Saves the baseline if there isn't one yet. Returns true when it wrote one.</summary>
    public static bool EnsureBaseline(NetworkSnapshot snapshot)
    {
        lock (Gate)
        {
            if (File.Exists(BaselineFile)) return false;
            try
            {
                // CreateNew: if another process wrote it in the meantime, theirs stays.
                using var stream = new FileStream(BaselineFile, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                System.Text.Json.JsonSerializer.Serialize(stream, snapshot, Json.Options);
                return true;
            }
            catch (IOException) when (File.Exists(BaselineFile))
            {
                return false;
            }
        }
    }

    public static NetworkSnapshot? Baseline() => Json.LoadStored<NetworkSnapshot>(BaselineFile);

    public static NetRun NewRun(NetRunKind kind, string title)
    {
        var now = DateTime.Now;
        return new NetRun { Id = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}", Kind = kind, Title = title, Started = now };
    }

    private static string PathFor(string runId)
    {
        if (runId.Length == 0 || runId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || runId.Contains(".."))
            throw new ArgumentException("Invalid run id.");
        return Path.Combine(RunsFolder, runId + ".json");
    }

    /// <summary>Writes a run to its own file. Only the run itself ever updates that file (pending → final status).</summary>
    public static void Save(NetRun run)
    {
        lock (Gate) Json.Save(PathFor(run.Id), run);
    }

    public static NetRun? Load(string runId)
    {
        lock (Gate) return Json.LoadStored<NetRun>(PathFor(runId));
    }

    /// <summary>All runs, newest first.</summary>
    public static List<NetRun> Runs()
    {
        lock (Gate)
        {
            if (!Directory.Exists(RunsFolder)) return [];
            return Directory.EnumerateFiles(RunsFolder, "*.json")
                .Select(f => Json.Load<NetRun>(f))
                .Where(r => r != null)
                .OrderByDescending(r => r!.Started)
                .ToList()!;
        }
    }

    /// <summary>Entry ids that a later run has already rolled back successfully.</summary>
    public static HashSet<string> RevertedEntryIds(IEnumerable<NetRun> runs) =>
        runs.SelectMany(r => r.Entries)
            .Where(e => e.Status is NetEntryStatus.Applied or NetEntryStatus.AlreadySet && e.RevertsEntryId != null)
            .Select(e => e.RevertsEntryId!)
            .ToHashSet();

    public static void Export(string path, NetworkSnapshot? current)
    {
        var export = new NetBackupExport
        {
            Baseline = Baseline(),
            Current = current,
            Runs = Runs(),
            Windows = WindowsVersion.Summary,
            AppVersion = AppInfo.Version,
        };
        Json.Save(path, export);
    }
}

/// <summary>Builds rollback plans from the history. The plans go through the same validated apply path as any change.</summary>
public static class NetworkRollback
{
    /// <summary>Undo every applied entry of one run, last change first.</summary>
    public static List<NetChange> ForRun(NetRun run, NetworkSnapshot current, List<string>? skipped = null)
    {
        var list = new List<NetChange>();
        foreach (var e in Enumerable.Reverse(run.Entries).Where(e => e.Status == NetEntryStatus.Applied))
            if (ForEntry(run, e, current, skipped) is { } c) list.Add(c);
        return list;
    }

    /// <summary>Undo one entry: set the setting back to the value it had before that change.</summary>
    public static NetChange? ForEntry(NetRun run, NetChangeRecord e, NetworkSnapshot current, List<string>? skipped = null)
    {
        if (e.OriginalValue == null) { skipped?.Add($"{e.Title}: there's no recorded original value."); return null; }
        var target = Retarget(e.Target, e.AdapterDescription, current);
        if (target == null) { skipped?.Add($"{e.AdapterName}: {e.Title}: the adapter ({e.AdapterDescription}) is not present."); return null; }
        var now = NetValues.Read(current, target);
        if (now == null) { skipped?.Add($"{e.AdapterName}: {e.Title}: no longer supported by the adapter."); return null; }
        if (string.Equals(now, e.OriginalValue, StringComparison.OrdinalIgnoreCase)) { skipped?.Add($"{(e.AdapterName.Length > 0 ? e.AdapterName + ": " : "")}{e.Title}: already at its original value."); return null; }
        var c = NetValues.Change(current, target, e.OriginalValue, $"Undo of '{run.Title}'");
        c.RevertsRunId = run.Id;
        c.RevertsEntryId = e.Id;
        return c;
    }

    /// <summary>
    /// Puts every setting Amethyst ever changed back to the value it had before Amethyst first changed it: the earliest
    /// recorded original for each setting across all runs.
    /// </summary>
    public static List<NetChange> FullRestore(IEnumerable<NetRun> runs, NetworkSnapshot current, List<string>? skipped = null)
    {
        var firsts = new Dictionary<NetTarget, (NetRun Run, NetChangeRecord Entry)>();
        foreach (var run in runs.OrderBy(r => r.Started))
            foreach (var e in run.Entries.Where(e => e.Status == NetEntryStatus.Applied).OrderBy(e => e.Time))
                firsts.TryAdd(e.Target, (run, e));
        var list = new List<NetChange>();
        foreach (var (run, e) in firsts.Values)
            if (ForEntry(run, e, current, skipped) is { } c)
            {
                c.Note = "Restore to the value before Amethyst's first change";
                list.Add(c);
            }
        return list;
    }

    /// <summary>The same setting on the adapter as it is now: by GUID, or by model when the driver was reinstalled.</summary>
    private static NetTarget? Retarget(NetTarget t, string description, NetworkSnapshot current)
    {
        if (t.AdapterGuid == null) return t;
        var a = current.Find(t.AdapterGuid, description);
        return a == null ? null : t with { AdapterGuid = a.Guid };
    }
}
