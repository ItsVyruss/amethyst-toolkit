using Amethyst.Core.Playbooks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class BundledPlaybookTests
{
    [Fact]
    public void A_bundled_playbook_is_imported_once_and_never_brought_back_after_removal()
    {
        if (PlaybookTests.SevenZip() == null) return; // archives can't be built without 7-Zip
        using var env = new TestEnv();
        var folder = Path.Combine(env.DataDir, "exe", "Playbooks");
        Directory.CreateDirectory(folder);
        PlaybookTests.Pack(PlaybookTests.MakePlaybook(Path.Combine(env.DataDir, "src"), "1", env.RegKey), Path.Combine(folder, "Amethyst.OS-v1.0.8.apbx"), encryptHeaders: true);

        var first = Assert.Single(BundledPlaybooks.Seed(folder));
        Assert.StartsWith("imported", first.Outcome);
        var entry = Assert.Single(PlaybookLibrary.All());
        Assert.Equal("1.0.8", entry.ActiveVersion); // the release version from the file name
        Assert.Equal("bundled", entry.Versions.Single().Source);

        Assert.Equal("offered before", Assert.Single(BundledPlaybooks.Seed(folder)).Outcome);
        Assert.Single(PlaybookLibrary.All());

        PlaybookLibrary.Remove(entry.Id);
        Assert.Equal("offered before", Assert.Single(BundledPlaybooks.Seed(folder)).Outcome);
        Assert.Empty(PlaybookLibrary.All());
    }

    [Fact]
    public void An_existing_official_playbook_is_left_alone()
    {
        if (PlaybookTests.SevenZip() == null) return;
        using var env = new TestEnv();
        PlaybookLibrary.Save(new PlaybookEntry { Id = "amethyst", Name = PlaybookSources.OfficialName, Title = "Amethyst OS", ActiveVersion = "1.0.9" });
        var folder = Path.Combine(env.DataDir, "exe", "Playbooks");
        Directory.CreateDirectory(folder);
        PlaybookTests.Pack(PlaybookTests.MakePlaybook(Path.Combine(env.DataDir, "src"), "1", env.RegKey), Path.Combine(folder, "Amethyst.OS-v1.0.8.apbx"), encryptHeaders: true);

        Assert.Contains("already in the library", Assert.Single(BundledPlaybooks.Seed(folder)).Outcome);
        Assert.Equal("amethyst", Assert.Single(PlaybookLibrary.All()).Id);
    }

    [Fact]
    public void A_damaged_file_is_reported_and_tried_again_next_start()
    {
        using var env = new TestEnv();
        var folder = Path.Combine(env.DataDir, "exe", "Playbooks");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "broken.apbx"), "not an archive");

        Assert.StartsWith("failed", Assert.Single(BundledPlaybooks.Seed(folder)).Outcome);
        Assert.StartsWith("failed", Assert.Single(BundledPlaybooks.Seed(folder)).Outcome);
        Assert.Empty(PlaybookLibrary.All());
    }

    [Fact]
    public void No_bundle_folder_is_nothing_to_do()
    {
        using var env = new TestEnv();
        Assert.Empty(BundledPlaybooks.Seed(Path.Combine(env.DataDir, "nowhere")));
    }
}
