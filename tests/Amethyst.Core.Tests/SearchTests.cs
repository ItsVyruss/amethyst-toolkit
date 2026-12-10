using Amethyst.Core.Power;
using Amethyst.Core.Search;

namespace Amethyst.Core.Tests;

public class SearchTests
{
    private static readonly SearchIndex Index = new([
        new("Tweak", "Turn off advertising ID", "Stops apps from using your advertising ID", "windows", "privacy.adid"),
        new("Tweak", "Game Mode", "Lets Windows prioritise the game you're playing", "windows", "gaming.gamemode"),
        new("Tweak", "Disable Game DVR", "Stops background recording of games", "windows", "gaming.dvr"),
        new("BIOS setting", "Global C-state Control", "Processor power states", "bios", "cstate"),
        new("Setting", "Check for updates on launch", "Looks for a new Amethyst version when the app starts", "settings", null, "update github release"),
    ]);

    [Fact]
    public void Every_word_has_to_match_somewhere()
    {
        Assert.Single(Index.Search("game recording"));
        Assert.Empty(Index.Search("game nonsense"));
    }

    [Fact]
    public void Partial_words_match_and_title_matches_rank_first()
    {
        var hits = Index.Search("gam");
        Assert.Equal(new[] { "Game Mode", "Disable Game DVR" }, hits.Take(2).Select(h => h.Entry.Title));
    }

    [Fact]
    public void Descriptions_category_and_keywords_are_searched()
    {
        Assert.Equal("Global C-state Control", Assert.Single(Index.Search("processor")).Entry.Title);
        Assert.Equal("Global C-state Control", Assert.Single(Index.Search("bios c-state")).Entry.Title);
        Assert.Equal("Check for updates on launch", Assert.Single(Index.Search("github")).Entry.Title);
    }

    [Fact]
    public void Title_matches_are_returned_for_highlighting()
    {
        var hit = Assert.Single(Index.Search("advert id"));
        Assert.Equal(new (int, int)[] { (9, 6), (21, 2) }, hit.TitleMatches);
    }

    [Fact]
    public void Overlapping_ranges_are_merged()
    {
        Assert.Equal(new (int, int)[] { (0, 6), (8, 2) }, SearchIndex.Merge([(0, 4), (2, 4), (8, 2)]));
    }

    [Fact]
    public void An_empty_query_finds_nothing() => Assert.Empty(Index.Search("  "));

    [Fact]
    public void The_active_power_plan_is_read_without_powercfg()
    {
        var plan = PowerService.ActivePlan();
        Assert.NotNull(plan);
        Assert.False(string.IsNullOrWhiteSpace(plan.Name));
        Assert.NotEqual(Guid.Empty, plan.Id);
    }
}
