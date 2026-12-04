using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Amethyst.Core.Updates;

namespace Amethyst.Core.Tests;

public class UpdateTests
{
    private static GitHubRelease Release(string tag, params string[] assets) => new()
    {
        Tag = tag, Body = "notes",
        Assets = assets.Select(a => new GitHubAsset { Name = a, Url = "https://github.com/x/y/releases/download/" + a }).ToList(),
    };

    [Fact]
    public void No_update_when_current_is_newest() =>
        Assert.Null(AppUpdater.Select(Release("v0.1.0", "SHA256SUMS.txt"), "0.1.0", false));

    [Fact]
    public void Picks_portable_or_installer_package()
    {
        var r = Release("v0.2.0", "SHA256SUMS.txt", AppUpdater.PortableAssetName("0.2.0"), AppUpdater.InstallerAssetName("0.2.0"));
        Assert.False(AppUpdater.Select(r, "0.1.0", installed: false)!.IsInstaller);
        Assert.True(AppUpdater.Select(r, "0.1.0", installed: true)!.IsInstaller);
    }

    [Fact]
    public void Refuses_releases_without_checksums() =>
        Assert.Throws<UpdateVerificationException>(() => AppUpdater.Select(Release("v0.2.0", AppUpdater.PortableAssetName("0.2.0")), "0.1.0", false));

    [Fact]
    public void Parses_sha256sum_files()
    {
        var hash = new string('a', 64);
        var map = AppUpdater.ParseChecksums($"{hash}  AmethystToolkit-1.0.0-portable-win-x64.zip\n{hash.ToUpper()} *setup.exe\ngarbage line\n");
        Assert.Equal(hash, map["AmethystToolkit-1.0.0-portable-win-x64.zip"]);
        Assert.Equal(hash, map["setup.exe"]);
        Assert.Equal(2, map.Count);
    }

    [Fact]
    public void Signatures_verify_only_with_the_right_key()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var data = Encoding.UTF8.GetBytes("checksums");
        var sig = Convert.ToBase64String(key.SignData(data, HashAlgorithmName.SHA256));
        var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        Assert.True(AppUpdater.VerifySignature(data, sig, pub));
        Assert.False(AppUpdater.VerifySignature(Encoding.UTF8.GetBytes("tampered"), sig, pub));
        Assert.False(AppUpdater.VerifySignature(data, sig, Convert.ToBase64String(other.ExportSubjectPublicKeyInfo())));
    }

    [Fact]
    public void Parses_github_release_json()
    {
        var json = """
            {"tag_name":"v1.2.3","name":"1.2.3","body":"Fixes","html_url":"https://github.com/a/b/releases/tag/v1.2.3","prerelease":false,"published_at":"2026-12-01T10:00:00Z",
             "assets":[{"name":"SHA256SUMS.txt","browser_download_url":"https://github.com/a/b/releases/download/v1.2.3/SHA256SUMS.txt","size":120,"digest":"sha256:abc"}]}
            """;
        var r = GitHubClient.ParseRelease(JsonDocument.Parse(json).RootElement);
        Assert.Equal("v1.2.3", r.Tag);
        Assert.Equal("sha256:abc", r.Assets.Single().Digest);
    }

    [Theory]
    [InlineData("ItsVyruss/amethyst-toolkit", "ItsVyruss", "amethyst-toolkit")]
    [InlineData("https://github.com/Owner/Repo", "Owner", "Repo")]
    [InlineData("https://github.com/Owner/Repo.git", "Owner", "Repo")]
    public void Parses_repositories(string text, string owner, string repo) =>
        Assert.Equal((owner, repo), GitHubClient.ParseRepository(text));

    [Fact]
    public void Rejects_non_github_sources()
    {
        Assert.Null(GitHubClient.ParseRepository("https://gitlab.com/a/b"));
        Assert.False(GitHubClient.IsGitHubHost("evil.example.com"));
        Assert.True(GitHubClient.IsGitHubHost("objects.githubusercontent.com"));
    }

    [Fact]
    public async Task Downloads_refuse_other_hosts_and_plain_http()
    {
        var client = new GitHubClient();
        await Assert.ThrowsAsync<GitHubException>(() => client.DownloadAsync("http://github.com/x", Path.GetTempFileName()));
        await Assert.ThrowsAsync<GitHubException>(() => client.DownloadAsync("https://example.com/x", Path.GetTempFileName()));
    }
}
