using System.Security.Cryptography;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Playbooks;

public sealed class PlaybookVersion
{
    public string Version { get; set; } = "";
    public DateTime Imported { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>"file" for a manual import, "github" for a downloaded update.</summary>
    public string Source { get; set; } = "file";
    public string? SourceDetail { get; set; }
    /// <summary>The &lt;Version&gt; in playbook.conf, when the version above came from the release tag or file name instead.</summary>
    public string? ConfigVersion { get; set; }
}

public sealed class AvailableUpdate
{
    public string Version { get; set; } = "";
    public string AssetName { get; set; } = "";
    public string Url { get; set; } = "";
    public string? Digest { get; set; }
    public long Size { get; set; }
    public string Notes { get; set; } = "";
    public string ReleaseUrl { get; set; } = "";
    public DateTime? Published { get; set; }
    /// <summary>"owner/repo" the update comes from.</summary>
    public string? Repository { get; set; }
}

public sealed class PlaybookEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Git { get; set; }
    /// <summary>The version that "Apply" uses. Downloading an update never changes this by itself.</summary>
    public string ActiveVersion { get; set; } = "";
    public List<PlaybookVersion> Versions { get; set; } = [];
    /// <summary>The user's option choices; kept across versions.</summary>
    public List<string> SelectedOptions { get; set; } = [];
    public bool OptionsCustomized { get; set; }
    /// <summary>Action keys the user turned off; kept across versions while the action is unchanged.</summary>
    public List<string> DisabledActions { get; set; } = [];
    public DateTime? LastUpdateCheck { get; set; }
    public string? LastUpdateError { get; set; }
    public AvailableUpdate? Update { get; set; }
    public DateTime? LastApplied { get; set; }
}

/// <summary>
/// Stores imported playbooks. Every version is kept: the original .apbx and its extracted contents live in
/// playbooks/{id}/{version}/. Importing never applies anything.
/// </summary>
public static class PlaybookLibrary
{
    private static readonly object Gate = new();
    private static string IndexPath => Path.Combine(AppPaths.Playbooks, "index.json");

    public static List<PlaybookEntry> All()
    {
        lock (Gate) return Json.LoadStored<List<PlaybookEntry>>(IndexPath) ?? [];
    }

    public static PlaybookEntry? Get(string id) => All().FirstOrDefault(p => p.Id == id);

    public static void Save(PlaybookEntry entry)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(IndexPath);
            var all = Json.LoadStored<List<PlaybookEntry>>(IndexPath) ?? [];
            var i = all.FindIndex(p => p.Id == entry.Id);
            if (i >= 0) all[i] = entry; else all.Add(entry);
            Json.Save(IndexPath, all);
        }
    }

    /// <summary>
    /// Changes one stored entry, starting from what is saved now rather than from a copy read earlier, so fields
    /// that another part of the app saved meanwhile (option choices, update info) aren't overwritten. Returns
    /// the updated entry, or null when it no longer exists (a removed playbook is not brought back).
    /// </summary>
    public static PlaybookEntry? Update(string id, Action<PlaybookEntry> change)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(IndexPath);
            var all = Json.LoadStored<List<PlaybookEntry>>(IndexPath) ?? [];
            var entry = all.FirstOrDefault(p => p.Id == id);
            if (entry == null) return null;
            change(entry);
            Json.Save(IndexPath, all);
            return entry;
        }
    }

    public static void Remove(string id)
    {
        lock (Gate)
        {
            using var hold = Json.Hold(IndexPath);
            var all = Json.LoadStored<List<PlaybookEntry>>(IndexPath) ?? [];
            all.RemoveAll(p => p.Id == id);
            Json.Save(IndexPath, all);
        }
        // Only ever a folder directly inside the library, whatever the index says.
        if (Safe(id) != id) { Log.Warn($"Playbook folder '{id}' was left: not a name Amethyst makes"); return; }
        var dir = Path.Combine(AppPaths.Playbooks, id);
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    public static string VersionDir(string id, string version) => Path.Combine(AppPaths.Playbooks, id, Safe(version));
    public static string ExtractedDir(string id, string version) => Path.Combine(VersionDir(id, version), "extracted");
    public static string RunsDir(string id) => AppPaths.Sub("playbooks", id, "runs");

    public static ParsedPlaybook Load(string id, string version) => PlaybookParser.Parse(ExtractedDir(id, version));

    public sealed record ImportResult(PlaybookEntry Entry, string Version, bool NewPlaybook, bool AlreadyHad);

    /// <summary>
    /// Chosen options the playbook leaves off by default. They usually switch a Windows feature off (clipboard
    /// history, printing, search), so the app names them before applying.
    /// </summary>
    public static List<PlaybookOption> Extras(PlaybookConfig config, IEnumerable<string> selected)
    {
        var chosen = new HashSet<string>(selected, StringComparer.OrdinalIgnoreCase);
        return config.Options.Where(o => !o.DefaultOn && chosen.Contains(o.Name)).ToList();
    }

    /// <summary>Puts the option choices back to what the playbook's active version suggests.</summary>
    public static PlaybookEntry? UseDefaultOptions(string id) => Update(id, e =>
    {
        e.SelectedOptions = Load(e.Id, e.ActiveVersion).Config.Options.Where(o => o.DefaultOn).Select(o => o.Name).ToList();
        e.OptionsCustomized = false;
    });

    /// <summary>
    /// Imports an .apbx. A new version of a known playbook is added beside the old one, not over it. The version
    /// is <paramref name="versionLabel"/> (a release tag) when given, else a version in the file name that refines
    /// playbook.conf's (e.g. "Amethyst.OS-v1.0.3.apbx" for &lt;Version&gt;1&lt;/Version&gt;), else playbook.conf's.
    /// With <paramref name="expectedId"/>, a file that turns out to be a different playbook is refused.
    /// </summary>
    public static ImportResult Import(string apbxPath, string source = "file", string? sourceDetail = null, string? versionLabel = null, string? expectedId = null)
    {
        // Streamed: playbooks can be hundreds of MB, and reading one whole just to hash it doubled peak memory.
        string hash;
        using (var stream = File.OpenRead(apbxPath)) hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
        // The same file is already here: say so without extracting it again.
        if (All().FirstOrDefault(p => (expectedId == null || p.Id == expectedId) && p.Versions.Any(v => v.Sha256 == hash)) is { } known)
            return new ImportResult(known, known.Versions.First(v => v.Sha256 == hash).Version, false, true);
        var staging = Path.Combine(AppPaths.Sub("playbooks", "_staging"), Guid.NewGuid().ToString("N"));
        try
        {
            ApbxArchive.Extract(apbxPath, staging);
            var parsed = PlaybookParser.Parse(staging);
            var config = parsed.Config;
            var id = Safe(string.IsNullOrWhiteSpace(config.UniqueId) ? config.Name : config.UniqueId).ToLowerInvariant();
            if (expectedId != null && id != expectedId)
                throw new InvalidDataException($"The downloaded file is a different playbook ({config.DisplayName}). Nothing was changed.");
            var version = versionLabel ?? PlaybookFileName.Version(apbxPath, config.Version) ?? config.Version;

            var entry = Get(id);
            var isNew = entry == null;
            entry ??= new PlaybookEntry
            {
                Id = id,
                ActiveVersion = version,
                SelectedOptions = config.Options.Where(o => o.DefaultOn).Select(o => o.Name).ToList(),
            };
            // The same file under any version label is already here.
            if (entry.Versions.FirstOrDefault(v => v.Sha256 == hash) is { } same) return new ImportResult(entry, same.Version, false, true);
            if (entry.Versions.Any(v => v.Version == version))
                throw new InvalidOperationException($"Version {version} of this playbook is already imported but the file is different. Remove that version first if you want to replace it.");

            var versionDir = VersionDir(id, version);
            Directory.CreateDirectory(versionDir);
            File.Copy(apbxPath, Path.Combine(versionDir, "original.apbx"), overwrite: true);
            var extracted = ExtractedDir(id, version);
            if (Directory.Exists(extracted)) Directory.Delete(extracted, true);
            Directory.Move(staging, extracted);

            entry.Name = config.Name;
            entry.Title = config.DisplayName;
            entry.Git = config.Git;
            entry.Versions.Add(new PlaybookVersion
            {
                Version = version, Imported = DateTime.Now, Sha256 = hash, Source = source, SourceDetail = sourceDetail,
                ConfigVersion = version != config.Version ? config.Version : null,
            });
            if (entry.Update != null && VersionCompare.Compare(entry.Update.Version, version) <= 0) entry.Update = null;
            Save(entry);
            OperationHistory.Add("Playbooks", $"Imported {entry.Title} {version}", OperationOutcome.Success);
            return new ImportResult(entry, version, isNew, false);
        }
        finally
        {
            // A virus scanner may still be reading it. That must not turn a finished import into a failed one.
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Log.Warn("Temporary playbook files: " + ex.Message); }
        }
    }

    private static readonly HashSet<string> Reserved = new(
        ["_staging", "index", "index.json", "runs", "CON", "PRN", "AUX", "NUL", .. Enumerable.Range(1, 9).SelectMany(n => new[] { "COM" + n, "LPT" + n })], StringComparer.OrdinalIgnoreCase);

    internal static string Safe(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => invalid.Contains(c) || c == ' ' ? '-' : c).ToArray()).Trim('-', '.');
        // Names with another meaning in the same folder, and the ones Windows keeps for devices.
        if (s.Length == 0) return "playbook";
        return Reserved.Contains(s.Split('.')[0]) || Reserved.Contains(s) ? "playbook-" + s : s;
    }
}

public static class VersionCompare
{
    /// <summary>Compares dotted versions ("1", "0.1", "v2.3.1"); missing parts count as zero.</summary>
    public static int Compare(string a, string b)
    {
        static int[] Parts(string v) => v.Trim().TrimStart('v', 'V').Split('-', '+')[0].Split('.')
            .Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
        var x = Parts(a); var y = Parts(b);
        for (var i = 0; i < Math.Max(x.Length, y.Length); i++)
        {
            var c = (i < x.Length ? x[i] : 0).CompareTo(i < y.Length ? y[i] : 0);
            if (c != 0) return c;
        }
        return 0;
    }
}

public sealed record PlaybookChange(DiffKindText Kind, string File, string Summary);

public enum DiffKindText { Added, Removed }

public static class PlaybookDiff
{
    /// <summary>Action-level differences between two versions. Changed actions appear as removed + added.</summary>
    public static (List<PlaybookChange> Changes, List<string> ConfigChanges) Compare(ParsedPlaybook from, ParsedPlaybook to)
    {
        var a = from.Actions.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First());
        var b = to.Actions.GroupBy(x => x.Key).ToDictionary(g => g.Key, g => g.First());
        var changes = new List<PlaybookChange>();
        changes.AddRange(a.Keys.Except(b.Keys).Select(k => new PlaybookChange(DiffKindText.Removed, a[k].SourceFile, a[k].Summary)));
        changes.AddRange(b.Keys.Except(a.Keys).Select(k => new PlaybookChange(DiffKindText.Added, b[k].SourceFile, b[k].Summary)));
        var conf = new List<string>();
        void Cmp(string label, string x, string y) { if (x != y) conf.Add($"{label}: \"{x}\" → \"{y}\""); }
        Cmp("Version", from.Config.Version, to.Config.Version);
        Cmp("Title", from.Config.DisplayName, to.Config.DisplayName);
        Cmp("Description", from.Config.Description, to.Config.Description);
        foreach (var o in to.Config.Options.Where(o => from.Config.Options.All(p => p.Name != o.Name))) conf.Add($"New option: {o.Text}");
        foreach (var o in from.Config.Options.Where(o => to.Config.Options.All(p => p.Name != o.Name))) conf.Add($"Removed option: {o.Text}");
        return (changes.OrderBy(c => c.File).ThenBy(c => c.Kind).ToList(), conf);
    }
}
