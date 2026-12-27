using Amethyst.Core.Power;
using Amethyst.Core.Library;
using Amethyst.Core.Navigation;
using Amethyst.Core.Search;
using Amethyst.Core.Tweaks;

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

    /// <summary>The real index of tweaks, tools and pages, without this PC's playbooks and BIOS file.</summary>
    private static readonly SearchIndex Real = new(LibrarySearch.Entries().Concat(NavCatalog.AllPages.Select(p =>
        new SearchEntry("Page", p.Title, p.Description, "page", p.Key, p.Keywords, LibrarySearch.PageBoost))));

    [Theory]
    [InlineData("ping", "netlatency", "tool:net-latency")]
    [InlineData("RAM", "tool:monitor-memory", "tool:memory-diagnostic")]
    [InlineData("startup", "startup", "tool:startup-apps")]
    [InlineData("startup", "tool:task-scheduler", "tool:startup-store-apps")]
    [InlineData("game fps", "tool:graphics-settings", "tool:captures")]
    [InlineData("hags", "tool:graphics-settings", "tool:graphics-settings")]
    [InlineData("USB", "tool:usb-power", "system.autorun")]
    [InlineData("VBS", "features", "tool:feature-state")]
    [InlineData("MenuShowDelay", "performance.menu-delay", "performance.menu-delay")]
    [InlineData("AllowTelemetry", "privacy.diagnostic-data", "privacy.diagnostic-data")]
    [InlineData("telemetry", "privacy.diagnostic-data", "privacy.diagtrack-service")]
    [InlineData("windows 11 taskbar", "explorer.widgets", "explorer.taskbar-left")]
    public void Searches_people_make_find_the_right_things(string query, params string[] expected)
    {
        var found = Real.Search(query, 15).Select(h => h.Entry.ItemId).ToList();
        foreach (var id in expected) Assert.True(found.Contains(id), $"'{query}' gave {string.Join(", ", found)}");
    }

    [Theory]
    [InlineData("privcy", "privacy")]
    [InlineData("latnecy", "latency")]
    [InlineData("notificatons", "notifications")]
    public void Misspelt_words_are_corrected_and_the_correction_is_reported(string typed, string meant)
    {
        Assert.NotEmpty(Real.Search(typed, 10, out var corrected));
        Assert.Equal(meant, corrected);
        Real.Search(meant, 10, out var none);
        Assert.Null(none);
    }

    [Fact]
    public void Short_words_only_match_at_the_start_of_a_word()
    {
        var i = new SearchIndex([new("x", "Program list", "", "a"), new("x", "RAM test", "", "b")]);
        Assert.Equal("RAM test", Assert.Single(i.Search("ram")).Entry.Title);
    }

    [Fact]
    public void Suggestions_lead_to_results()
    {
        foreach (var q in new[] { "lat", "ping", "gam", "vbs" })
        {
            var s = Real.Suggest(q);
            Assert.NotEmpty(s);
            Assert.All(s, x => Assert.NotEmpty(Real.Search(x)));
        }
        Assert.Empty(Real.Suggest(""));
    }

    [Fact]
    public void Tweak_results_say_where_the_tweak_lives() =>
        Assert.Equal("Gaming › Mouse and keyboard", LibrarySearch.Entries().Single(e => e.ItemId == "gaming.mouse-acceleration").Category);

    [Fact]
    public void Retired_tweaks_are_not_offered_by_search()
    {
        var retired = DefinitionCatalog.LoadEmbedded().Categories.SelectMany(c => c.Tweaks).Where(t => t.Retired).Select(t => t.Id).ToHashSet();
        Assert.DoesNotContain(LibrarySearch.Entries(), e => retired.Contains(e.ItemId!));
    }

    [Fact]
    public void Thousands_of_entries_search_quickly()
    {
        var many = new SearchIndex(Enumerable.Range(0, 60).SelectMany(_ => LibrarySearch.Entries()));
        many.Search("warm up");
        var t = System.Diagnostics.Stopwatch.StartNew();
        for (var i = 0; i < 10; i++) many.Search("game latency");
        Assert.True(t.ElapsedMilliseconds < 1500, $"{many.Count} entries: {t.ElapsedMilliseconds / 10} ms per search");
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
