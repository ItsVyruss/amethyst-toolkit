using System.Security.Cryptography;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Nvidia;

public sealed class NipCollectionManifest
{
    public string Version { get; set; } = "";
    public string? Notes { get; set; }
    public List<NipCollectionEntry> Profiles { get; set; } = [];
}

public sealed class NipCollectionEntry
{
    public string File { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
}

public sealed class NipLibraryItem
{
    public string Id { get; set; } = "";
    public string Title { get; set; } = "";
    public string Description { get; set; } = "";
    public string FileName { get; set; } = "";
    public bool Bundled { get; set; }
    public DateTime? Imported { get; set; }
    public string Sha256 { get; set; } = "";
    /// <summary>Path on disk (bundled files are unpacked to the data folder so they can be applied).</summary>
    public string Path { get; set; } = "";
}

/// <summary>
/// Bundled profiles ship inside the app (profiles/nvidia in the repo) with a collection.json manifest and
/// version. Imported profiles live in the data folder and are never touched by app updates. Amethyst does
/// not download NVIDIA profiles from anywhere: new bundled profiles arrive only with app releases.
/// </summary>
public static class NvidiaLibrary
{
    private const string ResourcePrefix = "nvidia/";
    private static string ImportIndex => System.IO.Path.Combine(AppPaths.NvidiaImported, "index.json");
    private static string BundledDir => AppPaths.Sub("nvidia", "bundled");
    private static string HistoryDir => AppPaths.Sub("nvidia", "bundled-history");

    public static NipCollectionManifest BundledManifest()
    {
        var json = ReadResource(ResourcePrefix + "collection.json");
        return json == null
            ? new NipCollectionManifest { Version = "none" }
            : System.Text.Json.JsonSerializer.Deserialize<NipCollectionManifest>(json, Json.Options) ?? new();
    }

    /// <summary>Unpacks the bundled collection to the data folder (refreshing it when the version changes).</summary>
    public static List<NipLibraryItem> Bundled()
    {
        var manifest = BundledManifest();
        var items = new List<NipLibraryItem>();
        var versionDir = System.IO.Path.Combine(BundledDir, Safe(manifest.Version));
        Directory.CreateDirectory(versionDir);
        foreach (var entry in manifest.Profiles)
        {
            var bytes = ReadResourceBytes(ResourcePrefix + entry.File);
            if (bytes == null) { Log.Warn($"Bundled NVIDIA profile missing from build: {entry.File}"); continue; }
            var path = System.IO.Path.Combine(versionDir, System.IO.Path.GetFileName(entry.File));
            if (!File.Exists(path) || !File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes)) File.WriteAllBytes(path, bytes);
            items.Add(new NipLibraryItem
            {
                Id = "bundled:" + entry.File, Title = entry.Title, Description = entry.Description, FileName = entry.File,
                Bundled = true, Sha256 = Hash(bytes), Path = path,
            });
        }
        return items;
    }

    /// <summary>The previous bundled collection version seen on this PC, so changes can be shown after an update.</summary>
    public static string? PreviousBundledVersion()
    {
        var versions = Directory.EnumerateDirectories(BundledDir).Select(System.IO.Path.GetFileName)
            .Where(v => v != Safe(BundledManifest().Version)).OrderByDescending(v => Directory.GetCreationTimeUtc(System.IO.Path.Combine(BundledDir, v!)))
            .ToList();
        return versions.FirstOrDefault();
    }

    public static string BundledPathForVersion(string version, string file) => System.IO.Path.Combine(BundledDir, Safe(version), System.IO.Path.GetFileName(file));

    public static List<NipLibraryItem> Imported()
    {
        var items = Json.LoadStored<List<NipLibraryItem>>(ImportIndex) ?? [];
        foreach (var i in items) i.Path = System.IO.Path.Combine(AppPaths.NvidiaImported, i.FileName);
        return items.Where(i => File.Exists(i.Path)).OrderByDescending(i => i.Imported).ToList();
    }

    /// <summary>Validates and copies a .nip into the library. Importing never applies anything.</summary>
    public static NipLibraryItem Import(string sourcePath) => Import(sourcePath, out _);

    /// <summary>Real .nip exports are a few KB to a few hundred KB; anything far larger isn't one.</summary>
    public const long MaxImportBytes = 16 * 1024 * 1024;

    /// <summary>As <see cref="Import(string)"/>; <paramref name="alreadyImported"/> is set when the same file was already in the library.</summary>
    public static NipLibraryItem Import(string sourcePath, out bool alreadyImported)
    {
        alreadyImported = false;
        var length = new FileInfo(sourcePath).Length;
        if (length > MaxImportBytes)
            throw new InvalidDataException($"The file is {length / 1048576.0:0.#} MB, far larger than any NVIDIA Profile Inspector export.");
        var bytes = File.ReadAllBytes(sourcePath);
        var profiles = NipFile.Parse(bytes); // throws with a clear message if invalid
        var hash = Hash(bytes);
        var items = Json.LoadStored<List<NipLibraryItem>>(ImportIndex) ?? [];
        var existing = items.FirstOrDefault(i => i.Sha256 == hash && File.Exists(System.IO.Path.Combine(AppPaths.NvidiaImported, i.FileName)));
        if (existing != null)
        {
            alreadyImported = true;
            existing.Path = System.IO.Path.Combine(AppPaths.NvidiaImported, existing.FileName);
            return existing;
        }
        // An index entry whose file was deleted outside Amethyst: drop it and import again.
        items.RemoveAll(i => i.Sha256 == hash);

        var baseName = System.IO.Path.GetFileNameWithoutExtension(sourcePath);
        var fileName = Safe(baseName) + ".nip";
        var n = 2;
        while (File.Exists(System.IO.Path.Combine(AppPaths.NvidiaImported, fileName))) fileName = $"{Safe(baseName)} ({n++}).nip";
        File.WriteAllBytes(System.IO.Path.Combine(AppPaths.NvidiaImported, fileName), bytes);
        var item = new NipLibraryItem
        {
            Id = "imported:" + fileName, Title = baseName, FileName = fileName, Imported = DateTime.Now, Sha256 = hash,
            Description = $"{profiles.Count} profile(s): {string.Join(", ", profiles.Take(3).Select(p => p.Name))}{(profiles.Count > 3 ? ", ..." : "")}",
        };
        items.Add(item);
        Json.Save(ImportIndex, items);
        item.Path = System.IO.Path.Combine(AppPaths.NvidiaImported, fileName);
        OperationHistory.Add("NVIDIA", $"Imported {fileName}", OperationOutcome.Success);
        return item;
    }

    public static void RemoveImported(NipLibraryItem item)
    {
        var items = Json.LoadStored<List<NipLibraryItem>>(ImportIndex) ?? [];
        items.RemoveAll(i => i.FileName == item.FileName);
        Json.Save(ImportIndex, items);
        var path = System.IO.Path.Combine(AppPaths.NvidiaImported, item.FileName);
        if (File.Exists(path)) File.Delete(path);
    }

    public static void Export(NipLibraryItem item, string destination) => File.Copy(item.Path, destination, overwrite: true);

    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string Safe(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var cleaned = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return cleaned.Length == 0 ? "profile" : cleaned;
    }

    private static string? ReadResource(string name)
    {
        var bytes = ReadResourceBytes(name);
        return bytes == null ? null : System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
    }

    internal static byte[]? ReadResourceBytes(string name)
    {
        using var s = typeof(NvidiaLibrary).Assembly.GetManifestResourceStream(name);
        if (s == null) return null;
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }
}
