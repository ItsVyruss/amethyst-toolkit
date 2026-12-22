using System.Security.Cryptography;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Updates;

namespace Amethyst.Core.Tests;

/// <summary>The playbook updater against fake GitHub releases (no network): official source, version labels from
/// release tags, checksum and identity checks, and that nothing the user has is replaced.</summary>
[Collection("registry")]
public sealed class PlaybookUpdateTests : IDisposable
{
    private readonly Func<string, string, CancellationToken, Task<GitHubRelease>> _fetch = PlaybookUpdates.FetchLatest;
    private readonly Func<string, string, CancellationToken, Task<string>> _download = PlaybookUpdates.Download;

    public void Dispose()
    {
        PlaybookUpdates.FetchLatest = _fetch;
        PlaybookUpdates.Download = _download;
    }

    /// <summary>An .apbx whose playbook.conf looks like Amethyst OS's: Name "Amethyst", Version "1", no Git, no UniqueId.</summary>
    private static string OfficialApbx(TestEnv env, string fileName, bool extraAction = false, string name = "Amethyst")
    {
        var dir = PlaybookTests.MakePlaybook(Path.Combine(env.DataDir, "src-" + Guid.NewGuid().ToString("N")[..6]), "1", env.RegKey, extraAction);
        var conf = Path.Combine(dir, "playbook.conf");
        var text = File.ReadAllText(conf)
            .Replace("<Name>Amethyst Test</Name>", $"<Name>{name}</Name>")
            .Replace("<UniqueId>6f1c2a3b-0000-4000-8000-000000000001</UniqueId>", "")
            .Replace("<Git>https://github.com/example/amethyst-test-playbook</Git>", "");
        File.WriteAllText(conf, text);
        return PlaybookTests.Pack(dir, Path.Combine(env.DataDir, fileName), encryptHeaders: true);
    }

    private static string Sha(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))).ToLowerInvariant();

    private static GitHubRelease Release(string tag, string? apbx, string notes = "- Fixed things.") => new()
    {
        Tag = tag, Body = notes, HtmlUrl = $"https://github.com/ItsVyruss/Amethyst-OS/releases/tag/{tag}", Published = new DateTime(2026, 12, 1),
        Assets = apbx == null ? [] : [new GitHubAsset { Name = "Amethyst.OS.apbx", Url = $"https://github.com/ItsVyruss/Amethyst-OS/releases/download/{tag}/Amethyst.OS.apbx", Size = new FileInfo(apbx).Length, Digest = "sha256:" + Sha(apbx) }],
    };

    /// <summary>Serves <paramref name="release"/> and copies <paramref name="file"/> as its download; records the repository asked for.</summary>
    private static List<string> Serve(GitHubRelease release, string? file)
    {
        var asked = new List<string>();
        PlaybookUpdates.FetchLatest = (owner, repo, _) => { asked.Add($"{owner}/{repo}"); return Task.FromResult(release); };
        PlaybookUpdates.Download = (_, dest, _) =>
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            File.Copy(file!, dest, true);
            return Task.FromResult(Sha(dest));
        };
        return asked;
    }

    /// <summary>What a run turns off beyond the playbook's suggestion is named before applying, and can be reset in one step.</summary>
    [Fact]
    public void Options_beyond_the_defaults_are_named_and_can_be_reset()
    {
        if (PlaybookTests.SevenZip() == null) return;
        using var env = new TestEnv();
        var entry = PlaybookLibrary.Import(OfficialApbx(env, "Amethyst.OS.apbx")).Entry;
        var config = PlaybookLibrary.Load(entry.Id, entry.ActiveVersion).Config;
        var defaults = entry.SelectedOptions.ToList();
        Assert.Contains(config.Options, o => !o.DefaultOn);
        Assert.Empty(PlaybookLibrary.Extras(config, defaults));

        entry.SelectedOptions = config.Options.Select(o => o.Name).ToList();
        entry.OptionsCustomized = true;
        PlaybookLibrary.Save(entry);
        Assert.Equal(config.Options.Where(o => !o.DefaultOn).Select(o => o.Name), PlaybookLibrary.Extras(config, entry.SelectedOptions).Select(o => o.Name));

        PlaybookLibrary.UseDefaultOptions(entry.Id);
        Assert.Equal(defaults, PlaybookLibrary.Get(entry.Id)!.SelectedOptions);
        Assert.False(PlaybookLibrary.Get(entry.Id)!.OptionsCustomized);
    }

    [Fact]
    public async Task Official_playbook_updates_from_amethyst_os_releases_and_keeps_user_choices()
    {
        if (PlaybookTests.SevenZip() == null) return;
        using var env = new TestEnv();
        var v102 = OfficialApbx(env, "Amethyst.OS.apbx");
        var first = PlaybookLibrary.Import(v102);
        Assert.Equal("1", first.Version); // no version in the name: playbook.conf's
        var entry = first.Entry;
        Assert.True(PlaybookSources.IsOfficial(entry));
        Assert.Equal("ItsVyruss/Amethyst-OS", PlaybookSources.For(entry));
        entry.SelectedOptions = ["other"];
        entry.OptionsCustomized = true;
        entry.DisabledActions = ["some-action"];
        PlaybookLibrary.Save(entry);

        // A newer release: offered, with versions, notes and the asset.
        var v103 = OfficialApbx(env, "new.apbx", extraAction: true);
        var asked = Serve(Release("v1.0.3", v103), v103);
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.Equal(["ItsVyruss/Amethyst-OS"], asked);
        Assert.Null(entry.LastUpdateError);
        Assert.Equal(("1.0.3", "Amethyst.OS.apbx", "- Fixed things."), (entry.Update!.Version, entry.Update.AssetName, entry.Update.Notes));
        Assert.True(PlaybookLibrary.Get(entry.Id)!.Update != null); // saved, so the dashboard and launch check see it

        // Download: added beside the old version under the release's version; nothing active or chosen changes.
        var result = await PlaybookUpdates.DownloadAsync(entry);
        Assert.Equal("1.0.3", result.Version);
        var after = PlaybookLibrary.Get(entry.Id)!;
        Assert.Equal("1", after.ActiveVersion);
        Assert.Equal(["1", "1.0.3"], after.Versions.Select(v => v.Version));
        Assert.Equal("1", after.Versions[1].ConfigVersion);
        Assert.Equal("github", after.Versions[1].Source);
        Assert.Equal(["other"], after.SelectedOptions);
        Assert.Equal(["some-action"], after.DisabledActions);
        Assert.Null(after.Update);
        Assert.True(File.Exists(Path.Combine(PlaybookLibrary.VersionDir(entry.Id, "1"), "original.apbx"))); // old version kept
        Assert.Equal(Sha(v102), Sha(Path.Combine(PlaybookLibrary.VersionDir(entry.Id, "1"), "original.apbx")));

        // Checking again: up to date. Importing the same file by hand is recognised, not duplicated.
        after = await PlaybookUpdates.CheckAsync(after);
        Assert.Null(after.Update);
        var again = PlaybookLibrary.Import(v103);
        Assert.True(again.AlreadyHad);
        Assert.Equal("1.0.3", again.Version);
    }

    [Fact]
    public async Task A_release_matching_an_imported_file_is_not_offered_again()
    {
        if (PlaybookTests.SevenZip() == null) return;
        using var env = new TestEnv();
        var file = OfficialApbx(env, "Amethyst.OS.apbx");
        var entry = PlaybookLibrary.Import(file).Entry; // imported by hand as "1"
        Serve(Release("v1.0.3", file), file);           // ...and it is the v1.0.3 release file
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.Null(entry.Update);
        Assert.Null(entry.LastUpdateError);
    }

    [Fact]
    public void Bundled_release_file_names_carry_the_version()
    {
        Assert.Equal("1.0.3", PlaybookFileName.Version(@"C:\x\Amethyst.OS-v1.0.3.apbx", "1"));
        Assert.Equal("1.0", PlaybookFileName.Version("test-1.0.apbx", "1.0"));
        Assert.Null(PlaybookFileName.Version("Amethyst.OS.apbx", "1"));
        Assert.Null(PlaybookFileName.Version("Amethyst.OS-v2.0.0.apbx", "1"));  // contradicts playbook.conf
        Assert.Null(PlaybookFileName.Version("thing-1.0.apbx", "1.2"));
    }

    [Fact]
    public void Release_assets_and_versions_are_checked()
    {
        var entry = new PlaybookEntry { Name = "Amethyst", Versions = [new PlaybookVersion { Version = "1.0.3", Sha256 = "aa" }] };
        GitHubRelease R(string tag, params string[] names) => new() { Tag = tag, Assets = names.Select(n => new GitHubAsset { Name = n, Url = "https://github.com/x/" + n, Digest = "sha256:bb" }).ToList() };

        Assert.Equal("1.0.4", PlaybookUpdates.Evaluate(entry, R("v1.0.4", "Amethyst.OS.apbx", "notes.txt"), "o/r")!.Version);
        Assert.Null(PlaybookUpdates.Evaluate(entry, R("v1.0.3", "Amethyst.OS.apbx"), "o/r"));
        Assert.Null(PlaybookUpdates.Evaluate(entry, R("v1.0.2", "Amethyst.OS.apbx"), "o/r")); // older than what's here
        Assert.Contains("no .apbx file", Assert.Throws<InvalidDataException>(() => PlaybookUpdates.Evaluate(entry, R("v1.0.4", "readme.md"), "o/r")).Message);
        Assert.Contains("2 .apbx files", Assert.Throws<InvalidDataException>(() => PlaybookUpdates.Evaluate(entry, R("v1.0.4", "a.apbx", "b.apbx"), "o/r")).Message);
        Assert.Contains("no version tag", Assert.Throws<InvalidDataException>(() => PlaybookUpdates.Evaluate(entry, R("", "a.apbx"), "o/r")).Message);

        // Other playbooks keep using their own <Git>; one without any has no source.
        Assert.Equal("https://github.com/a/b", PlaybookSources.For(new PlaybookEntry { Name = "Someone Else", Git = "https://github.com/a/b" }));
        Assert.Null(PlaybookSources.For(new PlaybookEntry { Name = "Someone Else" }));
        Assert.Equal(PlaybookSources.OfficialRepository, PlaybookSources.For(new PlaybookEntry { Name = "Amethyst", Git = "https://github.com/a/b" }));
    }

    [Fact]
    public async Task Failures_change_nothing_and_say_why()
    {
        if (PlaybookTests.SevenZip() == null) return;
        using var env = new TestEnv();
        var entry = PlaybookLibrary.Import(OfficialApbx(env, "Amethyst.OS.apbx")).Entry;

        // Network or API failure: recorded on the entry, nothing else changes.
        PlaybookUpdates.FetchLatest = (_, _, _) => throw new GitHubException("Could not reach GitHub. Check your internet connection.");
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.Contains("Could not reach GitHub", entry.LastUpdateError);
        Assert.Null(entry.Update);

        // A release without the asset.
        Serve(Release("v1.0.4", null), null);
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.Contains("has no .apbx file attached", entry.LastUpdateError);

        // A download that doesn't match GitHub's checksum is discarded.
        var good = OfficialApbx(env, "good.apbx", extraAction: true);
        var tampered = OfficialApbx(env, "tampered.apbx");
        var release = Release("v1.0.4", good);
        Serve(release, tampered);
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.NotNull(entry.Update);
        var ex = await Assert.ThrowsAsync<InvalidDataException>(() => PlaybookUpdates.DownloadAsync(entry));
        Assert.Contains("checksum", ex.Message);

        // A file that isn't a playbook archive at all.
        var junk = Path.Combine(env.DataDir, "junk.apbx");
        File.WriteAllText(junk, "not an archive");
        release.Assets[0].Digest = "sha256:" + Sha(junk);
        release.Assets[0].Size = new FileInfo(junk).Length;
        Serve(release, junk);
        entry = await PlaybookUpdates.CheckAsync(entry);
        await Assert.ThrowsAsync<InvalidDataException>(() => PlaybookUpdates.DownloadAsync(entry));

        // A valid playbook, but a different one.
        var other = OfficialApbx(env, "other.apbx", name: "Not Amethyst");
        release.Assets[0].Digest = "sha256:" + Sha(other);
        release.Assets[0].Size = new FileInfo(other).Length;
        Serve(release, other);
        entry = await PlaybookUpdates.CheckAsync(entry);
        Assert.Contains("different playbook", (await Assert.ThrowsAsync<InvalidDataException>(() => PlaybookUpdates.DownloadAsync(entry))).Message);

        var stored = PlaybookLibrary.Get(entry.Id)!;
        Assert.Equal(["1"], stored.Versions.Select(v => v.Version)); // nothing was added or replaced
        Assert.Equal("1", stored.ActiveVersion);
        Assert.Single(PlaybookLibrary.All());                        // the other playbook wasn't imported either
        Assert.Empty(Directory.EnumerateFiles(Infrastructure.AppPaths.UpdateStaging));
    }
}
