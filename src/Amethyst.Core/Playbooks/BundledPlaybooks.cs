using System.Security.Cryptography;
using Amethyst.Core.Infrastructure;

namespace Amethyst.Core.Playbooks;

/// <summary>
/// The Amethyst OS playbook shipped inside a release (an "Amethyst OS Playbook" folder next to the exe). On a fresh copy it is
/// imported into the library once, so it's on the Playbooks page straight away. Importing never applies anything.
/// </summary>
/// <remarks>
/// Each bundled file is offered once: its hash is remembered whether it was imported or skipped, so removing the
/// playbook from the library is respected and a later start doesn't bring it back. It's skipped when the library
/// already has the official playbook (any version): that copy updates from GitHub, and an older bundled version
/// beside it would only be clutter.
/// </remarks>
public static class BundledPlaybooks
{
    private static readonly object Gate = new();
    private static Task? _ready;

    public const string FolderName = "Amethyst OS Playbook";

    public static string Folder => Path.Combine(AppPaths.ExeDirectory, FolderName);

    private static string MarkerPath => Path.Combine(AppPaths.Playbooks, "bundled.json");

    /// <summary>Starts seeding in the background the first time it's read; completes when the library is ready to read.</summary>
    public static Task Ready
    {
        get { lock (Gate) return _ready ??= Task.Run(() => Seed(Folder)); }
    }

    public sealed record SeedResult(string File, string Outcome);

    private sealed class Marker
    {
        public List<string> Offered { get; set; } = [];
    }

    /// <summary>Imports each .apbx in <paramref name="folder"/> that hasn't been offered before. Never throws.</summary>
    public static List<SeedResult> Seed(string folder)
    {
        var results = new List<SeedResult>();
        try
        {
            if (!Directory.Exists(folder)) return results;
            var files = Directory.GetFiles(folder, "*.apbx");
            if (files.Length == 0) return results;
            var marker = Json.LoadStored<Marker>(MarkerPath) ?? new Marker();
            var changed = false;
            foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                var name = Path.GetFileName(file);
                try
                {
                    string hash;
                    using (var s = File.OpenRead(file)) hash = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
                    if (marker.Offered.Contains(hash)) { results.Add(new(name, "offered before")); continue; }
                    if (PlaybookLibrary.All().FirstOrDefault(PlaybookSources.IsOfficial) is { } existing)
                    {
                        results.Add(new(name, $"skipped: {existing.Title} {existing.ActiveVersion} is already in the library"));
                    }
                    else
                    {
                        var r = PlaybookLibrary.Import(file, "bundled", $"Included with Amethyst Toolkit {AppInfo.Version}");
                        results.Add(new(name, r.AlreadyHad ? "already in the library" : $"imported {r.Entry.Title} {r.Version}"));
                    }
                    marker.Offered.Add(hash);
                    changed = true;
                }
                catch (Exception ex)
                {
                    // Not remembered, so the next start tries again.
                    results.Add(new(name, "failed: " + ex.Message));
                    Log.Warn($"Bundled playbook {name} couldn't be imported: {ex.Message}");
                }
            }
            if (changed) Json.Save(MarkerPath, marker);
            foreach (var r in results) Log.Info($"Bundled playbook {r.File}: {r.Outcome}");
        }
        catch (Exception ex)
        {
            Log.Warn("Bundled playbooks: " + ex.Message);
        }
        return results;
    }
}
