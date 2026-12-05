using Amethyst.Core.Bios;
using Amethyst.Core.Playbooks;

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
}
