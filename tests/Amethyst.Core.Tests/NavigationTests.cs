using Amethyst.Core.Navigation;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

public class NavigationTests
{
    private static readonly List<NavPage> Pages = NavCatalog.AllPages.ToList();

    [Fact]
    public void Keys_and_titles_are_unique()
    {
        Assert.Equal(Pages.Count, Pages.Select(p => p.Key).Distinct().Count());
        // Related links are matched to a page by its title, and search shows titles, so two pages can't share one.
        Assert.Equal(Pages.Count, Pages.Select(p => p.Title).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        var areas = NavCatalog.AllAreas.ToList();
        Assert.Equal(["Dashboard", "PC Checker", "Master Profile", "Tweaks", "Playbooks", "Profiles", "Hardware and Drivers", "Graphics", "BIOS", "Monitoring", "Diagnostics", "Backups and History", "Settings"], NavCatalog.Primary.Select(a => a.Title));
        // Each caption is written once, above sections that sit together.
        var groups = NavCatalog.Primary.Select(a => a.Group).Where(g => g.Length > 0).ToList();
        Assert.Equal(["Optimize", "Hardware", "Tools", "Manage"], groups.Where((g, i) => i == 0 || groups[i - 1] != g));
        Assert.Equal(Library.Taxonomy.Categories.Select(c => c.Path), areas.Where(a => a.Parent == NavCatalog.Tweaks).Select(a => a.Key));
        Assert.Equal(areas.Count, areas.Select(a => a.Key).Distinct().Count());
        Assert.Equal(areas.Count, areas.Select(a => a.Title).Distinct().Count());
        Assert.Equal(areas.Count, areas.Select(a => a.Icon).Distinct().Count());
    }

    [Fact]
    public void Every_page_and_area_is_described_and_the_sidebar_stays_short()
    {
        foreach (var p in Pages)
        {
            Assert.False(string.IsNullOrWhiteSpace(p.Title), p.Key);
            Assert.True(p.Description.Length > 10, p.Key);
        }
        Assert.All(NavCatalog.AllAreas, a =>
        {
            Assert.NotEmpty(a.Pages);
            Assert.Single(a.Icon);
            Assert.True(a.Description.Length > 10, a.Key);
            Assert.Equal(a.Pages.Count, a.Pages.Select(p => p.TabLabel).Distinct().Count());
        });
        Assert.InRange(NavCatalog.Primary.Count(), 8, 13);
        // Whatever a check sends you to has to exist.
        Assert.All("power master storage gpudebloat nvidia nettcp netdns netethernet services startup features installed bios checker verify".Split(' '), k => Assert.NotNull(NavCatalog.Find(k)));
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
                // Pages in the same area are already one click away.
                Assert.NotEqual(NavCatalog.AreaOf(from), NavCatalog.AreaOf(key));
            }
        }
    }

    [Fact]
    public void Network_settings_are_together_with_recovery_last_and_measuring_is_under_diagnostics()
    {
        var network = NavCatalog.Areas.Single(s => s.Key == NavCatalog.Network).Pages.Select(p => p.Key).ToList();
        Assert.Equal(["cat-network", "netprofiles"], network.Take(2));
        Assert.Equal("netrecovery", network[^1]);
        Assert.All(NavCatalog.AllPages.Where(p => p.Key.StartsWith("net")), p => Assert.Contains(NavCatalog.AreaOf(p.Key)!.Key, new[] { NavCatalog.Network, "diagnostics" }));
    }

    /// <summary>Links, notifications and the release before this one use these keys.</summary>
    [Fact]
    public void Every_page_from_0_5_0_can_still_be_opened()
    {
        foreach (var key in "dashboard optimization pending applied netprofiles netdns nettcp netadapter netethernet netwifi netadvanced netrecovery nvidia gpudebloat services startup power bios playbooks sysinfo compare netdiag netlatency netstability profiles backups history settings updates about".Split(' '))
            Assert.True(NavCatalog.Find(key) != null, key);
    }

    /// <summary>A playbook is a package for a whole system, not a tweak: it has its own section and isn't listed among them.</summary>
    [Fact]
    public void Playbooks_are_separate_from_the_tweaks()
    {
        var area = NavCatalog.AreaOf("playbooks")!;
        Assert.Null(area.Parent);
        Assert.Equal("Playbooks", area.Title);
        Assert.DoesNotContain(Library.ToolCatalog.All, t => t.Target == "playbooks");
        Assert.DoesNotContain(Library.Taxonomy.Categories.SelectMany(c => c.SelfAndDescendants()), n => n.Title.Contains("playbook", StringComparison.OrdinalIgnoreCase));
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
