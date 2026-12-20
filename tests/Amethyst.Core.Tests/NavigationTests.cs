using Amethyst.Core.Navigation;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

public class NavigationTests
{
    private static readonly List<NavPage> Pages = NavCatalog.AllPages.ToList();

    [Fact]
    public void Keys_titles_and_icons_are_unique()
    {
        Assert.Equal(Pages.Count, Pages.Select(p => p.Key).Distinct().Count());
        // Page headers are matched to their sidebar entry by title, and search shows titles, so two pages can't share one.
        Assert.Equal(Pages.Count, Pages.Select(p => p.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(Pages.Count, Pages.Select(p => p.Icon).Distinct().Count());
        Assert.DoesNotContain(NavCatalog.AppIcons.Values, Pages.Select(p => p.Icon).Contains);
    }

    [Fact]
    public void Every_page_has_a_title_icon_and_description_and_every_group_has_pages()
    {
        foreach (var p in Pages)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Title), p.Key);
            Assert.Single(p.Icon);
            Assert.True(p.Description.Length > 10, p.Key);
        }
        Assert.All(NavCatalog.Sections, s => Assert.NotEmpty(s.Pages));
        Assert.Equal(NavCatalog.Sections.Count, NavCatalog.Sections.Select(s => s.Header).Distinct().Count());
        Assert.All(NavCatalog.Sections, s => Assert.Equal(s.Header.ToUpperInvariant(), s.Header));
    }

    [Fact]
    public void Related_links_point_to_other_existing_pages()
    {
        foreach (var (from, to) in NavCatalog.Related)
        {
            Assert.NotNull(NavCatalog.Find(from));
            Assert.InRange(to.Length, 1, 3);
            Assert.Equal(to.Length, to.Distinct().Count());
            foreach (var key in to)
            {
                Assert.NotEqual(from, key);
                Assert.True(NavCatalog.Find(key) != null, $"{from} links to missing page {key}");
            }
        }
    }

    [Fact]
    public void Network_pages_are_together_with_diagnostics_first_and_recovery_last()
    {
        var network = NavCatalog.Sections.Single(s => s.Header == NavCatalog.Network).Pages.Select(p => p.Key).ToList();
        Assert.Equal(11, network.Count);
        Assert.Equal("netdiag", network[0]);
        Assert.Equal("netrecovery", network[^1]);
        Assert.All(network, k => Assert.StartsWith("net", k));
        // Nothing network-specific outside the Network group.
        Assert.DoesNotContain(NavCatalog.AllPages, p => p.Key.StartsWith("net") && NavCatalog.SectionOf(p.Key) != NavCatalog.Network);
        Assert.Equal(NavCatalog.Network, NavCatalog.SectionOf("netdns"));
        Assert.Null(NavCatalog.SectionOf("settings"));
    }

    [Fact]
    public void App_modules_do_not_collide_with_built_in_pages()
    {
        var apps = DefinitionCatalog.LoadEmbedded().ByGroup("app").ToList();
        Assert.NotEmpty(apps);
        foreach (var c in apps)
        {
            Assert.Null(NavCatalog.Find(c.Id));
            Assert.DoesNotContain(Pages, p => string.Equals(p.Title, c.Title, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void The_network_tweak_category_no_longer_claims_a_dns_section()
    {
        var network = DefinitionCatalog.LoadEmbedded().Categories.Single(c => c.Id == "network");
        Assert.DoesNotContain("above", network.Description);
        Assert.Contains("Network pages", network.Description);
    }
}
