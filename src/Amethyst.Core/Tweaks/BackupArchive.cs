using System.Text.Json;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Registry;
using Amethyst.Core.Services;

namespace Amethyst.Core.Tweaks;

/// <summary>The original values Amethyst saved, in one file that can be kept elsewhere or read back in.</summary>
public sealed class BackupArchive
{
    public const int CurrentSchema = 1;
    private const int MaxFileBytes = 8 * 1024 * 1024, MaxValueChars = 64 * 1024;

    public int Schema { get; set; } = CurrentSchema;
    /// <summary>Has to be in the file: any other JSON would otherwise pass as an empty backup.</summary>
    public string Kind { get; set; } = "";
    public DateTime Exported { get; set; }
    public string AppVersion { get; set; } = "";
    public int WindowsBuild { get; set; }
    public Dictionary<string, TweakBackup> Tweaks { get; set; } = new();
    public Dictionary<string, ServiceBackup> Services { get; set; } = new();

    public static BackupArchive Export(string path)
    {
        var a = new BackupArchive { Kind = "amethyst-backup", Exported = DateTime.Now, AppVersion = AppInfo.Version, WindowsBuild = WindowsVersion.Build, Tweaks = BackupStore.All(), Services = ServiceBackups.All() };
        Json.Save(path, a);
        return a;
    }

    public sealed record ImportResult(int Added, int Kept, List<string> Skipped);

    /// <summary>
    /// Adds the originals from a file. Nothing on the PC changes until the user rolls something back. Backups this
    /// PC already has are kept, never replaced. Because a rollback writes these values, possibly as administrator,
    /// each one must belong to the tweak it is filed under; anything else is refused.
    /// </summary>
    public static ImportResult Import(string path, DefinitionCatalog? catalog = null)
    {
        catalog ??= DefinitionCatalog.Default;
        if (new FileInfo(path).Length > MaxFileBytes) throw new InvalidDataException("The file is too large to be an Amethyst backup.");
        BackupArchive? a;
        try { a = JsonSerializer.Deserialize<BackupArchive>(File.ReadAllText(path), Json.Options); }
        catch (JsonException) { throw new InvalidDataException("The file isn't an Amethyst backup, or it is damaged."); }
        if (a is not { Kind: "amethyst-backup", Tweaks: not null, Services: not null }) throw new InvalidDataException("The file isn't an Amethyst backup.");
        if (a.Schema > CurrentSchema) throw new InvalidDataException("This backup was made by a newer version of Amethyst. Update Amethyst to use it.");

        int added = 0, kept = 0;
        var skipped = new List<string>();
        foreach (var (id, backup) in a.Tweaks)
        {
            var tweak = catalog.Find(id);
            if (tweak == null) { skipped.Add($"{Short(id)}: this version of Amethyst doesn't have that tweak."); continue; }
            if (Check(tweak, backup) is { } problem) { skipped.Add($"{tweak.Name}: {problem}"); continue; }
            if (BackupStore.AddIfMissing(tweak.Id, backup)) added++; else kept++;
        }
        foreach (var (name, backup) in a.Services)
        {
            if (backup == null || !ServiceStartNames.Valid(backup.Start) || !ServiceManager.ValidName(name)) { skipped.Add($"Service {Short(name)}: the saved startup type isn't valid."); continue; }
            if (ServiceBackups.AddIfMissing(name, backup)) added++; else kept++;
        }
        return new(added, kept, skipped);
    }

    /// <summary>Why a tweak's saved values can't be trusted, or null when they are exactly values it can change.</summary>
    internal static string? Check(Tweak tweak, TweakBackup? backup)
    {
        if (backup?.Values is not { Count: > 0 }) return "the backup is empty.";
        var allowed = tweak.AllRegistryChanges().Select(c => (Path: Normal(c.Path), Name: c.Name.ToUpperInvariant())).ToHashSet();
        foreach (var v in backup.Values)
        {
            if (v?.Path == null || v.Name == null) return "a saved value is incomplete.";
            string path;
            try { path = Normal(v.Path); } catch (Exception) { return "a saved value has an invalid path."; }
            if (!allowed.Contains((path, v.Name.ToUpperInvariant()))) return "it contains a value this tweak doesn't change.";
            // Undo removes this key if it is empty, so it has to be on the way to the value.
            if (v.CreatedKey != null)
            {
                string created;
                try { created = Normal(v.CreatedKey); } catch (Exception) { return "a saved value has an invalid path."; }
                if (path != created && !path.StartsWith(created + "\\", StringComparison.Ordinal)) return "a saved key doesn't belong to its value.";
            }
            if (!v.Existed) continue;
            if (v.Kind == null || v.Data == null || v.Data.Length > MaxValueChars) return "a saved value is incomplete.";
            try { RegistryAccess.Decode(RegistryAccess.TextToKind(v.Kind), v.Data); }
            catch (Exception) { return "a saved value can't be read."; }
        }
        return null;
    }

    private static string Normal(string path) => RegistryLocation.Parse(path).ToString().TrimEnd('\\').ToUpperInvariant();
    private static string Short(string s) => s.Length > 60 ? s[..60] + "…" : s;
}
