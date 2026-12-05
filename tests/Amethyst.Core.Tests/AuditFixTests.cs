using Amethyst.Core.Bios;
using Amethyst.Core.Elevation;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.Registry;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>Regression tests for fixes from the December 2026 stability audit (see STABILITY_AUDIT.md).</summary>
[Collection("registry")]
public class AuditFixTests
{
    [Fact]
    public void A_number_read_back_with_leading_zeros_still_counts_as_written()
    {
        var current = NvramScript.Parse(BiosTests.Fixture());
        var change = BiosChange.For(current.Settings[1], "101", "test")!; // CPU Base Clock, currently 100
        var readBack = NvramScript.Parse(BiosTests.Fixture().Replace("Value\t=<100>", "Value\t=<0101>"));
        Assert.True(readBack.Holds(change));
        Assert.False(current.Holds(change));
    }

    [Fact]
    public void Updating_a_playbook_entry_keeps_newer_changes_and_never_revives_a_removed_one()
    {
        using var env = new TestEnv();
        PlaybookLibrary.Save(new PlaybookEntry { Id = "test", Title = "Test", SelectedOptions = ["a"] });
        var stale = PlaybookLibrary.Get("test")!;   // read before a long operation...
        var fresh = PlaybookLibrary.Get("test")!;
        fresh.SelectedOptions.Add("b");             // ...while the user changes an option
        PlaybookLibrary.Save(fresh);

        PlaybookLibrary.Update(stale.Id, e => e.LastApplied = new DateTime(2026, 1, 1));
        var stored = PlaybookLibrary.Get("test")!;
        Assert.Equal(["a", "b"], stored.SelectedOptions);
        Assert.Equal(new DateTime(2026, 1, 1), stored.LastApplied);

        PlaybookLibrary.Remove("test");
        Assert.Null(PlaybookLibrary.Update("test", e => e.LastApplied = DateTime.Now));
        Assert.Empty(PlaybookLibrary.All());
    }

    /// <summary>The fixture with the Global C-state Control block (token 0A, offset 03) listed a second time.</summary>
    private static string FixtureWithDuplicate()
    {
        var text = BiosTests.Fixture();
        var start = text.IndexOf("Setup Question\t= Global C-state Control", StringComparison.Ordinal);
        var end = text.IndexOf("\r\n\r\n", start, StringComparison.Ordinal);
        return text + "\r\n" + text[start..end] + "\r\n";
    }

    [Fact]
    public void A_BIOS_setting_listed_twice_is_changed_in_every_copy()
    {
        var script = NvramScript.Parse(FixtureWithDuplicate());
        var copies = script.Settings.Where(s => s.Key == "0A/03").ToList();
        Assert.Equal(2, copies.Count);

        var change = BiosChange.For(copies[0], "Disabled", "test")!;
        Assert.True(script.Apply(change));
        Assert.All(copies, s => Assert.Equal("Disabled", s.CurrentLabel));
        Assert.True(script.Holds(change));
        Assert.True(NvramScript.Parse(script.ToText()).Holds(change));

        // A read-back where only the first copy took the new value is not a success.
        var firstOnly = NvramScript.Parse(FixtureWithDuplicate());
        firstOnly.SetOption(firstOnly.Settings.First(s => s.Key == "0A/03"), "00");
        Assert.False(firstOnly.Holds(change));
    }

    [Fact]
    public void A_BIOS_change_that_does_not_fit_is_refused_without_editing_anything()
    {
        var text = BiosTests.Fixture();
        var script = NvramScript.Parse(text);
        Assert.False(script.Apply(new BiosChange { Key = "0A/03", Name = "Global C-state Control", To = "Nope", ToCode = "7F" }));
        Assert.False(script.Apply(new BiosChange { Key = "2B/46", Name = "CPU Base Clock", To = "999" })); // width 01 holds 0-255
        Assert.Equal(text, script.ToText());
    }

    [Fact]
    public void The_admin_worker_only_runs_the_job_file_it_was_started_for()
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes("{\"title\":\"x\"}");
        var hash = Elevated.JobHash(bytes);
        Assert.True(Elevated.JobMatches(bytes, hash));
        Assert.True(Elevated.JobMatches(bytes, hash.ToLowerInvariant()));
        Assert.False(Elevated.JobMatches(System.Text.Encoding.UTF8.GetBytes("{\"title\":\"y\"}"), hash));
        Assert.False(Elevated.JobMatches(bytes, null));
        Assert.False(Elevated.JobMatches(bytes, ""));
    }

    [Fact]
    public void Undo_without_a_backup_removes_a_key_whose_existence_is_the_tweak()
    {
        using var env = new TestEnv();
        var reg = new RegistryAccess();
        var clsid = env.RegKey + @"\CLSID\{test}";
        var tweak = new Tweak
        {
            Id = "test.classic-menu", Name = "Test",
            Registry = [new RegistryChange { Path = clsid + @"\InprocServer32", Name = "", Type = "string", Value = "", RemoveKeyIfEmpty = clsid }],
        };
        reg.Write(clsid + @"\InprocServer32", "", "string", ""); // applied outside Amethyst, so no backup
        Assert.True(new TweakEngine(reg).Undo(tweak).Success);
        Assert.False(reg.KeyExists(clsid));
        Assert.True(reg.KeyExists(env.RegKey + @"\CLSID"));

        // A key that still holds something else is left alone.
        reg.Write(clsid + @"\InprocServer32", "", "string", "");
        reg.Write(clsid, "Other", "string", "keep");
        new TweakEngine(reg).Undo(tweak);
        Assert.Equal("keep", reg.Read(clsid, "Other").Data);
    }

    [Fact]
    public void The_classic_context_menu_tweak_removes_its_key_on_undo()
    {
        var change = DefinitionCatalog.Default.Find("explorer.classic-context-menu")!.AllRegistryChanges().Single();
        Assert.Equal(@"HKCU\Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}", change.RemoveKeyIfEmpty);
        Assert.StartsWith(change.RemoveKeyIfEmpty + @"\", change.Path);
    }

    [Theory]
    [InlineData(5, 100, 5, 100)]
    [InlineData(-3, 150, 0, 100)]
    [InlineData(80, 20, 80, 80)]  // the maximum never goes below the minimum
    [InlineData(0, 0, 0, 5)]      // or below 5%
    public void Processor_limits_are_kept_in_range(int min, int max, int wantMin, int wantMax) =>
        Assert.Equal((wantMin, wantMax), PowerService.ClampLimits(min, max));
}
