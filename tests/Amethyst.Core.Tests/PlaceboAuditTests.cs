using System.Text.Json;
using System.Text.RegularExpressions;
using Amethyst.Core.Gpu;
using Amethyst.Core.Library;
using Amethyst.Core.Navigation;
using Amethyst.Core.Network;
using Amethyst.Core.Power;
using Amethyst.Core.Registry;
using Amethyst.Core.Search;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

/// <summary>Performance tuning belongs to playbooks. These keep it, and claims about it, from coming back into the Toolkit's own features.</summary>
[Collection("registry")]
public class PlaceboAuditTests
{
    private static readonly DefinitionCatalog Catalog = DefinitionCatalog.LoadEmbedded();
    private static readonly List<Tweak> Offered = Catalog.Categories.SelectMany(c => c.Tweaks).Where(t => !t.Retired).ToList();

    /// <summary>Registry values and services that are performance tuning, myths or both.</summary>
    [Fact]
    public void No_offered_tweak_writes_a_performance_value()
    {
        string[] values = ["HwSchMode", "SystemResponsiveness", "NetworkThrottlingIndex", "Win32PrioritySeparation", "TcpAckFrequency", "TCPNoDelay", "StartupDelayInMSec", "GameDVR_FSEBehaviorMode", "AutoGameModeEnabled",
            "LargeSystemCache", "DisablePagingExecutive", "GPU Priority", "Scheduling Category", "PowerThrottlingOff"];
        string[] services = ["SysMain", "WSearch", "MapsBroker", "RetailDemo", "Fax"];
        foreach (var t in Offered)
        {
            Assert.DoesNotContain(t.Registry, r => values.Contains(r.Name, StringComparer.OrdinalIgnoreCase));
            Assert.DoesNotContain(t.Services, s => services.Contains(s.Name, StringComparer.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Nothing_offered_touches_security_or_turns_off_windows_update()
    {
        var bad = new Regex(@"Windows Defender|WinDefend|SmartScreen|mpssvc|FirewallPolicy|EnableLUA|ConsentPrompt|DeviceGuard|HypervisorEnforced|SecureBoot|SecurityHealth|MitigationOptions|NoAutoUpdate|wuauserv|WaaSMedic|UsoSvc|SafeBrowsing|BraveShields|DisableAutoUpdate", RegexOptions.IgnoreCase);
        foreach (var t in Offered.Where(t => t.Kind == TweakKind.Toggle))
        {
            Assert.All(t.AllRegistryChanges(), c => Assert.DoesNotMatch(bad, c.ToString()));
            Assert.All(t.Services, s => Assert.DoesNotMatch(bad, s.Name));
        }
    }

    [Fact]
    public void Texts_do_not_promise_speed()
    {
        var claim = new Regex(@"\b(snappier|boosts|higher (fps|frame rates?)|more fps|(lower|reduces?|less) (input lag|latency|ping)|(?<!not a )(faster|speeds? up) (pc|windows|games?|internet))\b", RegexOptions.IgnoreCase);
        var texts = Offered.SelectMany(t => new[] { t.Name, t.Description, t.Impact, t.Effect ?? "", t.Technical ?? "" })
            .Concat(Catalog.Categories.SelectMany(c => new[] { c.Title, c.Description }))
            .Concat(ToolCatalog.All.SelectMany(t => new[] { t.Name, t.Description }))
            .Concat(TweakProfiles.BuiltIn(Catalog).SelectMany(p => new[] { p.Name, p.Description }))
            .Concat(NetworkProfiles.All.SelectMany(p => new[] { p.Name, p.Summary, p.Details }))
            .Concat(NavCatalog.AllPages.SelectMany(p => new[] { p.Title, p.Description, p.Keywords }))
            .Concat(Taxonomy.Categories.SelectMany(c => c.SelfAndDescendants()).SelectMany(n => new[] { n.Title, n.Description }));
        Assert.All(texts, t => Assert.DoesNotMatch(claim, t));
    }

    /// <summary>What was removed can't be found, isn't a category any more, and is refused, but is still known by its id.</summary>
    [Theory]
    [InlineData("gaming.hags")]
    [InlineData("performance.search-indexing")]
    public void Removed_tweaks_are_refused_and_hidden_but_still_defined(string id)
    {
        var t = Catalog.Find(id)!;
        Assert.True(t.Retired);
        Assert.False(new TweakEngine().Apply(t).Success);
        Assert.DoesNotContain(LibrarySearch.Entries(), e => e.ItemId == id);
        Assert.All(TweakProfiles.BuiltIn(Catalog), p => Assert.DoesNotContain(id, p.Tweaks));
    }

    /// <summary>The real definition, pointed at a throwaway key: an original saved by an older version is put back exactly.</summary>
    [Fact]
    public void A_backup_of_gpu_scheduling_from_an_older_version_can_still_be_undone()
    {
        using var env = new TestEnv();
        var shipped = Catalog.Find("gaming.hags")!;
        var change = Assert.Single(shipped.Registry);
        var t = JsonSerializer.Deserialize<Tweak>(JsonSerializer.Serialize(shipped))!;
        t.Registry = [new RegistryChange { Path = env.RegKey, Name = change.Name, Type = change.Type, Value = change.Value, Default = change.Default }];
        var reg = new RegistryAccess();
        reg.Write(env.RegKey, change.Name, "dword", "1");
        t.Retired = false;
        t.MinBuild = 0;
        Assert.True(new TweakEngine(reg).Apply(t).Success);
        t.Retired = true;
        var undo = new TweakEngine(reg).Undo(t);
        Assert.True(undo.Success, undo.Message);
        Assert.Equal("1", reg.Read(env.RegKey, change.Name).Data);
    }

    /// <summary>Profiles saved or exported by 0.7.0 may list what is gone. They still load, and say what was skipped.</summary>
    [Fact]
    public void An_old_profile_with_removed_tweaks_still_imports()
    {
        using var env = new TestEnv();
        var file = Path.Combine(env.DataDir, "old.json");
        File.WriteAllText(file, """{ "schema": 1, "name": "Old", "tweaks": ["gaming.hags", "performance.search-indexing", "gaming.mouse-acceleration"] }""");
        var p = TweakProfiles.Import(file, out var notes, Catalog);
        Assert.Equal(["gaming.mouse-acceleration"], p.Tweaks);
        Assert.Equal(2, notes.Count);
    }

    [Fact]
    public void Favorites_and_dates_that_point_to_removed_items_are_harmless()
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.DataDir, "library.json"),
            """{"favorites":["gaming.hags","tool:performance-options","explorer.dark-mode"],"collections":[{"id":"c","name":"Mine","items":["performance.search-indexing"]}],"profilesApplied":{"max-performance":"2026-12-24T10:00:00"}}""");
        var l = UserLibrary.Current;
        Assert.Equal(3, l.Favorites.Count);
        Assert.Null(LibraryCatalog.Find("tool:performance-options"));
        Assert.Equal(["gaming.hags", "explorer.dark-mode"], l.Favorites.Select(LibraryCatalog.Find).OfType<LibraryEntry>().Select(e => e.Id));
        Assert.True(l.ProfilesApplied.ContainsKey("max-performance"));
    }

    // ---------- Network ----------

    [Fact]
    public void Network_profiles_are_defaults_stability_and_your_own()
    {
        Assert.Equal([NetProfile.Balanced, NetProfile.MaxStability, NetProfile.Custom], NetworkProfiles.All.Select(p => p.Id));
        Assert.Equal(NetworkProfiles.All.Length, Enum.GetValues<NetProfile>().Length);
    }

    [Theory]
    [InlineData("autotuning", "Disabled", "Normal")]
    [InlineData("autotuning", "Experimental", "Normal")]
    [InlineData("congestion", "BBR2", "CUBIC")]
    [InlineData("ecn", "Enabled", "Disabled")]
    [InlineData("rss", "Disabled", "Enabled")]
    public void Tcp_settings_can_only_go_back_to_the_default(string key, string current, string fallback)
    {
        Assert.Equal([current, fallback], NetValues.TcpChoices(key, current).Select(c => c.Value));
        Assert.Equal([fallback], NetValues.TcpChoices(key, fallback).Select(c => c.Value));
        Assert.Equal([fallback], NetValues.TcpChoices(key, null).Select(c => c.Value));
    }

    /// <summary>Undoing an earlier change, or applying a saved Custom profile, may need a value the page no longer offers.</summary>
    [Fact]
    public void Values_the_tcp_page_no_longer_offers_can_still_be_restored()
    {
        var s = NetFixtures.Snapshot();
        s.Build = 26100;
        foreach (var (key, value) in new[] { ("congestion", "BBR2"), ("autotuning", "Restricted"), ("ecn", "Enabled") })
            Assert.Null(NetValues.Validate(NetValues.Change(s, new NetTarget(NetSettingKind.TcpGlobal, key), value), s));
    }

    // ---------- GPU, power ----------

    [Fact]
    public void The_nvidia_opt_out_only_writes_the_value_the_control_panel_reads()
    {
        var rule = NvidiaCatalog.Rules.Single(r => r.Id == "nv.setting.telemetry");
        Assert.Equal("OptInOrOutPreference", Assert.Single(rule.Settings).Name);
    }

    [Fact]
    public void An_ultimate_performance_plan_that_already_exists_is_still_listed_by_name()
    {
        var plan = Assert.Single(PowerService.ParseList("Power Scheme GUID: e9a42b02-d5df-448d-aa00-03f14749eb61  (Ultimate Performance) *"));
        Assert.True(plan is { Active: true, IsBuiltIn: true, Name: "Ultimate Performance" });
    }
}
