using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.Core.Playbooks;

/// <summary>
/// Playbook updates follow AME's convention: playbook.conf's &lt;Git&gt; names a repository whose latest
/// release tag is the version and whose single .apbx asset is the playbook. Checking only records what is
/// available; downloading imports it as a new version beside the old one; switching is a separate step.
/// </summary>
public static class PlaybookUpdates
{
    public static async Task<PlaybookEntry> CheckAsync(PlaybookEntry entry, CancellationToken ct = default)
    {
        entry.LastUpdateCheck = DateTime.Now;
        entry.LastUpdateError = null;
        try
        {
            var repo = GitHubClient.ParseRepository(entry.Git);
            if (entry.Git == null) throw new InvalidOperationException("This playbook has no update source (<Git> in playbook.conf).");
            if (repo == null) throw new InvalidOperationException($"Only GitHub update sources are supported ({entry.Git}).");
            var release = await new GitHubClient().LatestReleaseAsync(repo.Value.Owner, repo.Value.Repo, ct);
            var assets = release.Assets.Where(a => a.Name.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase)).ToList();
            if (assets.Count != 1) throw new InvalidOperationException($"The latest release has {assets.Count} .apbx files; exactly one is expected.");
            var newest = entry.Versions.Select(v => v.Version).OrderByDescending(v => v, Comparer<string>.Create(VersionCompare.Compare)).First();
            entry.Update = VersionCompare.Compare(release.Tag, newest) > 0
                ? new AvailableUpdate
                {
                    Version = release.Tag.TrimStart('v', 'V'), AssetName = assets[0].Name, Url = assets[0].Url, Digest = assets[0].Digest,
                    Notes = release.Body, ReleaseUrl = release.HtmlUrl,
                }
                : null;
        }
        catch (Exception ex)
        {
            entry.LastUpdateError = ex.Message;
            Log.Warn($"Playbook update check for {entry.Title}: {ex.Message}");
        }
        PlaybookLibrary.Save(entry);
        return entry;
    }

    /// <summary>Downloads the available update and imports it as a new version. Does not activate it.</summary>
    public static async Task<PlaybookLibrary.ImportResult> DownloadAsync(PlaybookEntry entry, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var update = entry.Update ?? throw new InvalidOperationException("No update is available.");
        var file = Path.Combine(AppPaths.UpdateStaging, Guid.NewGuid().ToString("N") + ".apbx");
        try
        {
            var hash = await new GitHubClient().DownloadAsync(update.Url, file, progress, ct);
            if (update.Digest is { } digest && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
                && !digest[7..].Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded playbook does not match GitHub's published checksum. It was discarded.");
            var result = PlaybookLibrary.Import(file, "github", update.ReleaseUrl);
            if (VersionCompare.Compare(result.Version, update.Version) != 0)
                Log.Warn($"Release tag {update.Version} but playbook.conf says {result.Version}");
            return result;
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }
}
