using System.Text.RegularExpressions;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.Core.Playbooks;

/// <summary>Where each playbook's updates come from.</summary>
public static class PlaybookSources
{
    /// <summary>The official home of the Amethyst OS playbook. Its releases carry the .apbx as an asset.</summary>
    public const string OfficialRepository = "ItsVyruss/Amethyst-OS";
    public const string OfficialReleasesUrl = "https://github.com/ItsVyruss/Amethyst-OS/releases";

    /// <summary>The Amethyst OS playbook's playbook.conf name.</summary>
    public const string OfficialName = "Amethyst";

    public static bool IsOfficial(PlaybookEntry entry) => entry.Name.Equals(OfficialName, StringComparison.OrdinalIgnoreCase);

    /// <summary>The Amethyst OS playbook always updates from the official repository; other playbooks use their own &lt;Git&gt;.</summary>
    public static string? For(PlaybookEntry entry) => IsOfficial(entry) ? OfficialRepository : entry.Git;
}

/// <summary>
/// Playbook updates come from the latest published GitHub release of the playbook's source repository: the
/// release tag is the version and its .apbx asset is the playbook. Checking only records what is available;
/// downloading verifies the file and imports it as a new version beside the old one; switching is a separate,
/// confirmed step, so nothing the user has is ever overwritten.
/// </summary>
public static class PlaybookUpdates
{
    /// <summary>Replaced by tests to serve releases without the network.</summary>
    internal static Func<string, string, CancellationToken, Task<GitHubRelease>> FetchLatest { get; set; } =
        (owner, repo, ct) => new GitHubClient().LatestReleaseAsync(owner, repo, ct);

    internal static Func<string, string, CancellationToken, Task<string>> Download { get; set; } =
        (url, file, ct) => new GitHubClient().DownloadAsync(url, file, null, ct);

    public static async Task<PlaybookEntry> CheckAsync(PlaybookEntry entry, CancellationToken ct = default)
    {
        entry.LastUpdateCheck = DateTime.Now;
        entry.LastUpdateError = null;
        try
        {
            var source = PlaybookSources.For(entry)
                ?? throw new InvalidOperationException("This playbook has no update source (<Git> in playbook.conf).");
            var repo = GitHubClient.ParseRepository(source)
                ?? throw new InvalidOperationException($"Only GitHub update sources are supported ({source}).");
            var release = await FetchLatest(repo.Owner, repo.Repo, ct);
            entry.Update = Evaluate(entry, release, $"{repo.Owner}/{repo.Repo}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A failed check keeps any update found earlier; it just records why this one failed.
            entry.LastUpdateError = ex.Message;
            Log.Warn($"Playbook update check for {entry.Title}: {ex.Message}");
        }
        // Only the update fields: the check takes a while, and the user may change options meanwhile.
        var checkedAt = entry.LastUpdateCheck; var error = entry.LastUpdateError; var update = entry.Update;
        return PlaybookLibrary.Update(entry.Id, e => { e.LastUpdateCheck = checkedAt; e.LastUpdateError = error; e.Update = update; }) ?? entry;
    }

    /// <summary>
    /// What the latest release offers this playbook, or null when it's already installed: the same file (by
    /// GitHub's checksum) or a version that isn't newer than the newest one here.
    /// </summary>
    public static AvailableUpdate? Evaluate(PlaybookEntry entry, GitHubRelease release, string repository)
    {
        var version = release.Tag.Trim().TrimStart('v', 'V');
        if (version.Length == 0) throw new InvalidDataException($"The latest release of {repository} has no version tag.");
        var asset = PickAsset(release, repository);
        var digest = Sha256Of(asset.Digest);
        if (digest != null && entry.Versions.Any(v => v.Sha256.Equals(digest, StringComparison.OrdinalIgnoreCase))) return null;
        var newest = entry.Versions.Select(v => v.Version).OrderByDescending(v => v, Comparer<string>.Create(VersionCompare.Compare)).FirstOrDefault();
        if (newest != null && VersionCompare.Compare(version, newest) <= 0) return null;
        return new AvailableUpdate
        {
            Version = version, AssetName = asset.Name, Url = asset.Url, Digest = asset.Digest, Size = asset.Size,
            Notes = release.Body, ReleaseUrl = release.HtmlUrl, Published = release.Published, Repository = repository,
        };
    }

    /// <summary>The release's one .apbx asset, or a clear error when there's none or more than one.</summary>
    public static GitHubAsset PickAsset(GitHubRelease release, string repository)
    {
        var apbx = release.Assets.Where(a => a.Name.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase)).ToList();
        return apbx.Count switch
        {
            1 => apbx[0],
            0 => throw new InvalidDataException($"The latest release of {repository} ({release.Tag}) has no .apbx file attached."),
            _ => throw new InvalidDataException($"The latest release of {repository} ({release.Tag}) has {apbx.Count} .apbx files ({string.Join(", ", apbx.Select(a => a.Name))}); it isn't clear which one is the playbook."),
        };
    }

    /// <summary>
    /// Downloads the available update, checks it against GitHub's published checksum, confirms it's a valid
    /// playbook and the same playbook, and imports it as a new version. Does not switch to it or apply it.
    /// </summary>
    public static async Task<PlaybookLibrary.ImportResult> DownloadAsync(PlaybookEntry entry, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var update = entry.Update ?? throw new InvalidOperationException("No update is available.");
        var file = Path.Combine(AppPaths.UpdateStaging, Guid.NewGuid().ToString("N") + ".apbx");
        try
        {
            var hash = await Download(update.Url, file, ct);
            if (Sha256Of(update.Digest) is { } expected && !expected.Equals(hash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The downloaded playbook does not match GitHub's published checksum. It was discarded and nothing was changed.");
            if (update.Size > 0 && new FileInfo(file).Length != update.Size)
                throw new InvalidDataException("The downloaded playbook is incomplete. It was discarded and nothing was changed.");
            // Off the caller's thread: extracting can take a moment, and the caller is usually the UI.
            var result = await Task.Run(() => PlaybookLibrary.Import(file, "github", update.ReleaseUrl, versionLabel: update.Version, expectedId: entry.Id), ct);
            Log.Info($"Downloaded {entry.Title} {update.Version} from {update.Repository ?? update.ReleaseUrl}");
            return result;
        }
        finally
        {
            if (File.Exists(file)) File.Delete(file);
        }
    }

    private static string? Sha256Of(string? digest) =>
        digest != null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
}

/// <summary>Version numbers in .apbx file names, e.g. "Amethyst.OS-v1.0.3.apbx".</summary>
public static partial class PlaybookFileName
{
    [GeneratedRegex(@"[-_ ]v?(?<v>\d+(?:\.\d+){1,3})\.apbx$", RegexOptions.IgnoreCase)]
    private static partial Regex VersionInName();

    /// <summary>
    /// The version in the file name when it refines the one in playbook.conf, i.e. starts with the same numbers
    /// ("1" in the conf and "1.0.3" in the name); otherwise null, and the conf's version is used.
    /// </summary>
    public static string? Version(string path, string configVersion)
    {
        var m = VersionInName().Match(Path.GetFileName(path));
        if (!m.Success) return null;
        var fromName = m.Groups["v"].Value;
        var name = fromName.Split('.');
        var conf = configVersion.Trim().TrimStart('v', 'V').Split('.');
        if (conf.Length > name.Length) return null;
        for (var i = 0; i < conf.Length; i++)
            if (!int.TryParse(conf[i], out var a) || !int.TryParse(name[i], out var b) || a != b) return null;
        return fromName;
    }
}
