using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;

namespace Amethyst.Core.Tweaks;

public sealed class TweakBackup
{
    public DateTime Captured { get; set; }
    /// <summary>What captured it: shown with the backup. Empty in backups made before 0.5.0.</summary>
    public string AppVersion { get; set; } = "";
    public int WindowsBuild { get; set; }
    /// <summary>What the tweak was about to write, as text, for the record.</summary>
    public List<string> Intended { get; set; } = [];
    public List<RegistrySnapshot> Values { get; set; } = [];
}

/// <summary>
/// The original registry values captured the first time a tweak is applied. Undo puts these back exactly.
/// The file is re-read on every access because the elevated worker writes it from another process.
/// </summary>
public static class BackupStore
{
    private static string FilePath => Path.Combine(AppPaths.Backups, "tweaks.json");
    private static readonly object Gate = new();

    public static Dictionary<string, TweakBackup> All()
    {
        lock (Gate) return Json.LoadStored<Dictionary<string, TweakBackup>>(FilePath) ?? new();
    }

    public static TweakBackup? Get(string tweakId) => All().GetValueOrDefault(tweakId);

    /// <summary>Stores only if there is no backup yet, so re-applying never replaces the true original. False when there was one.</summary>
    public static bool AddIfMissing(string tweakId, TweakBackup backup)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(FilePath);
            var all = Json.LoadStored<Dictionary<string, TweakBackup>>(FilePath) ?? new();
            if (all.ContainsKey(tweakId)) return false;
            all[tweakId] = backup;
            Json.Save(FilePath, all);
            return true;
        }
    }

    public static void Remove(string tweakId)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(FilePath);
            var all = Json.LoadStored<Dictionary<string, TweakBackup>>(FilePath) ?? new();
            if (all.Remove(tweakId)) Json.Save(FilePath, all);
        }
    }
}
