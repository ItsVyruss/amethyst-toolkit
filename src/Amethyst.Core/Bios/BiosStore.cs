using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Bios;

public sealed class BiosSnapshotInfo
{
    public string Id { get; set; } = "";
    public DateTime Created { get; set; }
    public string Board { get; set; } = "";
    public string BiosVersion { get; set; } = "";
    public string? HiiCrc32 { get; set; }
    public string? ScewinVersion { get; set; }
    public int Count { get; set; }
    public string Note { get; set; } = "";
    /// <summary>"manual", "auto" (made before applying), or "imported".</summary>
    public string Kind { get; set; } = "manual";
    /// <summary>Of the file, to notice when it was changed later. Empty for backups an older Amethyst made.</summary>
    public string Sha256 { get; set; } = "";
}

public enum BiosChangeStatus
{
    /// <summary>Not attempted (the job stopped first).</summary>
    Pending,
    /// <summary>Read back from NVRAM after the import: the new value is stored.</summary>
    Written,
    /// <summary>Read back after the import and still the old value: the BIOS refused or ignored it.</summary>
    NotWritten,
    /// <summary>The setting wasn't in the fresh read (BIOS layout changed).</summary>
    Missing,
    /// <summary>Read again after a restart and the firmware kept it.</summary>
    Confirmed,
    /// <summary>Read again after a restart and it had gone back (e.g. the BIOS reset after a failed boot).</summary>
    Reverted,
}

public sealed class BiosChangeResult
{
    public BiosChange Change { get; set; } = new();
    public BiosChangeStatus Status { get; set; }
    public string Detail { get; set; } = "";
}

/// <summary>One "apply" through SCEWIN, kept so the result can be confirmed after the next restart.</summary>
public sealed class BiosApplyRecord
{
    public string Id { get; set; } = "";
    public DateTime Started { get; set; }
    public DateTime Finished { get; set; }
    public string Source { get; set; } = "";
    public string? BackupId { get; set; }
    public string? HiiCrc32 { get; set; }
    public List<BiosChangeResult> Changes { get; set; } = [];
    /// <summary>SCEWIN's own warnings and errors during the import.</summary>
    public List<string> Problems { get; set; } = [];
    /// <summary>Settings that changed although nobody asked for it.</summary>
    public List<string> SideEffects { get; set; } = [];
    public bool ScewinSaidNotModified { get; set; }
    public string? ImportLog { get; set; }
    public string? Error { get; set; }
    public DateTime? ConfirmedAt { get; set; }

    public int Count(BiosChangeStatus s) => Changes.Count(c => c.Status == s);

    public bool AwaitingRestart => Error == null && ConfirmedAt == null && Count(BiosChangeStatus.Written) > 0;

    /// <summary>True when Windows has started since the changes were written.</summary>
    public bool RestartedSince => BiosStore.BootTime > Finished;

    public string Headline
    {
        get
        {
            if (Error != null && Count(BiosChangeStatus.Written) == 0) return "Not applied";
            var total = Changes.Count;
            if (ConfirmedAt != null)
            {
                var kept = Count(BiosChangeStatus.Confirmed);
                return kept == total ? $"Confirmed after restart: all {total} kept" : $"After restart: {kept} of {total} kept";
            }
            var written = Count(BiosChangeStatus.Written);
            if (written == 0) return "Nothing was written";
            return written == total ? $"Written to NVRAM: {written} of {total}. Restart to use them" : $"Partly written: {written} of {total}. Restart to use them";
        }
    }
}

/// <summary>Everything SCEWIN-related lives under the data folder, so app updates never touch it.</summary>
public static class BiosStore
{
    public static string Root => AppPaths.Sub("bios");
    public static string CurrentPath => Path.Combine(Root, "current.txt");
    private static string CurrentInfoPath => Path.Combine(Root, "current.json");
    public static string BackupsDir => AppPaths.Sub("bios", "backups");
    public static string RunsDir => AppPaths.Sub("bios", "runs");
    public static string LogsDir => AppPaths.Sub("bios", "logs");
    internal static string TempDir => AppPaths.Sub("bios", "tmp");

    public static DateTime BootTime => DateTime.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);

    public static BiosSnapshotInfo? CurrentInfo => File.Exists(CurrentPath) ? Json.Load<BiosSnapshotInfo>(CurrentInfoPath) : null;

    public static NvramScript? LoadCurrent() => File.Exists(CurrentPath) ? NvramScript.Load(CurrentPath) : null;

    internal static BiosSnapshotInfo Describe(NvramScript script, string id, string note, string kind) => new()
    {
        Id = id, Created = DateTime.Now, Note = note, Kind = kind,
        Board = BiosHardware.Current.Board, BiosVersion = BiosHardware.Current.BiosVersion,
        HiiCrc32 = script.HiiCrc32, ScewinVersion = script.UtilityVersion, Count = script.Settings.Count,
    };

    internal static void SetCurrent(string scriptPath)
    {
        var script = NvramScript.Load(scriptPath);
        File.Copy(scriptPath, CurrentPath, overwrite: true);
        Json.Save(CurrentInfoPath, Describe(script, "current", "", "read"));
    }

    public static List<BiosSnapshotInfo> Backups() =>
        Directory.EnumerateFiles(BackupsDir, "*.json").Select(Json.Load<BiosSnapshotInfo>)
            .Where(b => b != null && File.Exists(BackupPath(b.Id))).Cast<BiosSnapshotInfo>()
            .OrderByDescending(b => b.Created).ToList();

    public static string BackupPath(string id) => Path.Combine(BackupsDir, id + ".txt");

    public static BiosSnapshotInfo AddBackup(string scriptPath, string note, string kind)
    {
        var script = NvramScript.Load(scriptPath); // only valid scripts become backups
        var id = DateTime.Now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..4];
        File.Copy(scriptPath, BackupPath(id));
        var info = Describe(script, id, note, kind);
        if (kind == "imported") { info.Board = ""; info.BiosVersion = ""; }
        info.Sha256 = BiosTransaction.Hash(BackupPath(id));
        Json.Save(Path.Combine(BackupsDir, id + ".json"), info);
        File.SetAttributes(BackupPath(id), File.GetAttributes(BackupPath(id)) | FileAttributes.ReadOnly);
        return info;
    }

    /// <summary>Throws when a backup isn't what was saved.</summary>
    public static void CheckBackup(string id)
    {
        var info = Json.LoadStored<BiosSnapshotInfo>(Path.Combine(BackupsDir, id + ".json"));
        if (info is { Sha256.Length: > 0 } && !info.Sha256.Equals(BiosTransaction.Hash(BackupPath(id)), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("This backup was changed after it was saved, so it isn't used.");
    }

    public static BiosSnapshotInfo ImportBackup(string path) => AddBackup(path, "Imported from " + Path.GetFileName(path), "imported");

    public static void DeleteBackup(string id)
    {
        if (File.Exists(BackupPath(id))) File.SetAttributes(BackupPath(id), FileAttributes.Normal);
        File.Delete(BackupPath(id));
        File.Delete(Path.Combine(BackupsDir, id + ".json"));
    }

    public static List<BiosApplyRecord> Runs() =>
        Directory.EnumerateFiles(RunsDir, "*.json").Select(Json.Load<BiosApplyRecord>)
            .Where(r => r != null).Cast<BiosApplyRecord>().OrderByDescending(r => r.Started).ToList();

    public static BiosApplyRecord? Run(string id) => Json.LoadStored<BiosApplyRecord>(Path.Combine(RunsDir, id + ".json"));

    internal static void Save(BiosApplyRecord r) => Json.Save(Path.Combine(RunsDir, r.Id + ".json"), r);
}

/// <summary>Differences between two scripts, as changes that turn <c>current</c> into <c>target</c>.</summary>
public static class BiosDiff
{
    public sealed record Result(List<BiosChange> Changes, bool SameLayout, int Unmatched);

    /// <summary>
    /// With the same HIICrc32 (same BIOS build) settings are matched by token and offset. Otherwise only by name,
    /// and only names that appear once in both files and values this BIOS offers; everything else is counted as
    /// unmatched rather than guessed.
    /// </summary>
    public static Result Between(NvramScript current, NvramScript target, string source)
    {
        var same = current.HiiCrc32 != null && string.Equals(current.HiiCrc32, target.HiiCrc32, StringComparison.OrdinalIgnoreCase);
        var changes = new List<BiosChange>();
        var unmatched = 0;
        if (same)
        {
            foreach (var t in target.Settings)
            {
                var c = current.Find(t.Key);
                if (c == null || c.Kind != t.Kind || !c.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase)) { unmatched++; continue; }
                try
                {
                    if (Make(c, t, source, byCode: true) is { } change) changes.Add(change);
                }
                catch (ArgumentException) { unmatched++; }
            }
            return new Result(changes, true, unmatched);
        }
        var currentByName = current.Settings.GroupBy(s => BiosPresets.Normal(s.Name)).Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());
        foreach (var group in target.Settings.GroupBy(s => BiosPresets.Normal(s.Name)))
        {
            if (group.Count() != 1 || !currentByName.TryGetValue(group.Key, out var c)) { unmatched += group.Count(); continue; }
            var t = group.First();
            if (c.Kind != t.Kind) { unmatched++; continue; }
            try
            {
                if (Make(c, t, source, byCode: false) is { } change) changes.Add(change);
            }
            catch (ArgumentException) { unmatched++; }
        }
        return new Result(changes, false, unmatched);
    }

    private static BiosChange? Make(NvramSetting c, NvramSetting t, string source, bool byCode) => t.Kind switch
    {
        NvramKind.Options when t.CurrentCode != null => (byCode ? c.FindOption("[" + t.CurrentCode + "]") : c.FindOption(t.CurrentLabel)) is { } option
            ? BiosChange.For(c, "[" + option.Code + "]", source)
            : throw new ArgumentException("value not offered"),
        NvramKind.Number => BiosChange.For(c, t.Value, source),
        _ => null,
    };
}
