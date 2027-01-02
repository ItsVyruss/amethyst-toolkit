using Amethyst.Core.Library;
using Amethyst.Core.Navigation;
using Amethyst.Core.Tweaks;

namespace Amethyst.Core.Tests;

[Collection("registry")]
public class LibraryTests
{
    private static readonly DefinitionCatalog Catalog = DefinitionCatalog.LoadEmbedded();
    private static readonly List<Tweak> Tweaks = Catalog.Categories.SelectMany(c => c.Tweaks).ToList();
    private static readonly IReadOnlyList<LibraryEntry> Entries = LibraryCatalog.Build(Catalog);
    private static EntryState State(TweakStatus s, bool backup = false, DateTime? changed = null) => new(new TweakState(s), backup, changed, false);

    /// <summary>Ids key backups, profiles and history. These shipped in 0.5.0; a release may add ids but never drop or rename one.</summary>
    [Fact]
    public void Every_id_from_0_5_0_still_exists()
    {
        var shipped = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "TestData", "tweak-ids-0.5.0.txt")).Where(l => l.Length > 0).ToList();
        Assert.Equal(78, shipped.Count);
        Assert.Empty(shipped.Except(Tweaks.Select(t => t.Id)));
    }

    [Fact]
    public void Every_tweak_and_tool_is_sorted_into_a_subcategory_that_exists()
    {
        foreach (var e in Entries)
        {
            Assert.NotEqual(Taxonomy.Unsorted, e.Path);
            foreach (var p in e.Also.Prepend(e.Path))
            {
                Assert.True(Taxonomy.Find(p) != null, $"{e.Id}: {p}");
                Assert.Contains('/', p);
            }
            Assert.NotEmpty(e.Tags);
            Assert.All(e.Tags, t => Assert.True(Tags.IsKnown(t), $"{e.Id}: {t}"));
        }
        Assert.Equal(Entries.Count, Entries.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public void Every_subcategory_has_something_in_it()
    {
        var offered = Entries.Where(e => e.Tweak is not { Retired: true }).ToList();
        foreach (var n in Taxonomy.Categories.SelectMany(c => c.SelfAndDescendants())) Assert.True(offered.Any(e => e.IsIn(n.Path)), n.Path + " is empty");
    }

    [Fact]
    public void Tools_open_existing_pages_and_only_windows_own_programs()
    {
        // The build server runs Windows Server, which lacks some of Windows 10 and 11's programs (System Restore).
        var client = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion", "InstallationType", null) as string == "Client";
        foreach (var t in ToolCatalog.All)
        {
            Assert.True(t.Description.Length > 10 && t.Name.Length > 2, t.Id);
            Assert.DoesNotContain("defender", (t.Target + t.Args).ToLowerInvariant());
            Assert.True(t.Requires == null || HardwareFacts.Known.Contains(t.Requires), t.Id);
            switch (t.Kind)
            {
                case ToolKind.Page: Assert.True(NavCatalog.Find(t.Target) != null, $"{t.Id}: {t.Target}"); break;
                case ToolKind.WindowsSettings: Assert.Matches("^ms-settings:[a-z-]+$", t.Target); break;
                default:
                    Assert.Matches(@"^[A-Za-z0-9]+\.(exe|msc|cpl)$", t.Target);
                    Assert.True(!client || File.Exists(Path.Combine(Environment.SystemDirectory, t.Target)), $"{t.Id}: {t.Target} isn't in System32");
                    break;
            }
        }
    }

    /// <summary>The categorizer has to find the right main category by itself for nearly everything already filed by hand.</summary>
    [Fact]
    public void The_categorizer_agrees_with_the_hand_sorted_tweaks()
    {
        var misses = new List<string>();
        var unsure = 0;
        foreach (var t in Tweaks)
        {
            var (path, confidence, _) = Categorizer.Suggest(t);
            if (confidence < Categorizer.Threshold) { unsure++; continue; }
            var places = t.Also.Append(t.Place!).Select(Taxonomy.Root);
            if (!places.Contains(Taxonomy.Root(path))) misses.Add($"{t.Id}: {path} ({confidence}) instead of {t.Place}");
        }
        Assert.True(misses.Count == 0, "Confident but wrong: " + string.Join(", ", misses));
        Assert.True(unsure <= Tweaks.Count / 5, $"{unsure} of {Tweaks.Count} unsure");
    }

    [Fact]
    public void A_new_tweak_is_placed_and_tagged_without_being_told()
    {
        var t = new Tweak
        {
            Id = "x.y", Name = "Stop suggested content in Settings", Description = "Hides adverts for apps.", Audit = AuditClass.Verified, MinBuild = 22000,
            Registry = [new RegistryChange { Path = @"HKCU\Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", Name = "SubscribedContent-1Enabled", Value = "0" }],
        };
        var p = Categorizer.Place(t);
        Assert.Equal("privacy/advertising", p.Path);
        Assert.False(p.Declared);
        Assert.Contains("Privacy", p.Tags);
        Assert.Contains(Tags.Windows11, p.Tags);
        Assert.DoesNotContain(Tags.Windows10, p.Tags);
        Assert.Contains(Tags.Reversible, p.Tags);
        Assert.NotEmpty(p.Evidence);
    }

    [Fact]
    public void An_unclear_tweak_goes_to_unsorted_and_is_reported()
    {
        var t = new Tweak { Id = "x.z", Name = "Frobnicate", Description = "Sets a value.", Registry = [new RegistryChange { Path = @"HKCU\Software\Vendor", Name = "V", Value = "1" }] };
        Assert.True(Categorizer.Place(t).NeedsReview);
        Assert.Contains(DefinitionCatalog.Validate([new TweakCategory { SourceFile = "x.json", Tweaks = [t] }]), p => p.Contains("too uncertain"));
    }

    [Fact]
    public void Wrong_places_tags_and_duplicate_targets_are_reported()
    {
        Tweak Make(string id, string place, params string[] tags) => new()
        {
            Id = id, Name = "Same name", Description = "d", Place = place, Tags = [.. tags],
            Registry = [new RegistryChange { Path = @"HKCU\Software\X", Name = "V", Value = "1" }],
        };
        var problems = DefinitionCatalog.Validate([new TweakCategory { SourceFile = "x.json", Tweaks = [Make("a.a", "privacy"), Make("a.b", "nowhere/at-all", "Turbo", Tags.Reversible)] }]);
        Assert.Contains(problems, p => p.Contains("unknown place 'privacy'"));
        Assert.Contains(problems, p => p.Contains("unknown place 'nowhere/at-all'"));
        Assert.Contains(problems, p => p.Contains("unknown tag 'Turbo'"));
        Assert.Contains(problems, p => p.Contains("worked out automatically"));
        Assert.Contains(problems, p => p.Contains("both change"));
        Assert.Contains(problems, p => p.Contains("both are named"));
    }

    [Fact]
    public void Filters_combine()
    {
        var mouse = Entries.Single(e => e.Id == "gaming.mouse-acceleration");
        var on = State(TweakStatus.Applied);
        Assert.True(LibraryCatalog.Matches(mouse, on, new() { Node = "gaming" }));
        Assert.True(LibraryCatalog.Matches(mouse, on, new() { Node = "devices/hid", Tag = "Mouse", Status = "applied", Reversible = true }));
        Assert.False(LibraryCatalog.Matches(mouse, on, new() { Node = "privacy" }));
        Assert.False(LibraryCatalog.Matches(mouse, on, new() { Status = "notApplied" }));
        Assert.True(LibraryCatalog.Matches(mouse, on, new() { Words = ["mousespeed"] }));
        Assert.False(LibraryCatalog.Matches(mouse, State(TweakStatus.Unavailable), new() { Compatibility = CompatibilityFilter.ThisPc }));
        Assert.False(LibraryCatalog.Matches(mouse, on, new() { Risk = mouse.Risk == Risk.Safe ? Risk.Advanced : Risk.Safe }));
        var tool = Entries.First(e => e.Tool != null);
        Assert.True(LibraryCatalog.Matches(tool, default(EntryState) with { State = TweakState.NotApplied }, new() { Status = "tools" }));
        Assert.False(LibraryCatalog.Matches(tool, on, new() { Status = "applied" }));
    }

    [Fact]
    public void Retired_tweaks_show_only_while_amethysts_change_is_in_place()
    {
        var retired = Entries.First(e => e.Tweak is { Retired: true });
        Assert.False(LibraryCatalog.Matches(retired, State(TweakStatus.NotApplied, backup: true), new()));
        Assert.False(LibraryCatalog.Matches(retired, State(TweakStatus.Applied), new()));
        Assert.True(LibraryCatalog.Matches(retired, State(TweakStatus.Applied, backup: true), new()));
    }

    [Fact]
    public void Sort_orders_do_what_they_say()
    {
        var items = Entries.Where(e => e.Tweak is { Retired: false }).ToList();
        var applied = items[10].Id;
        EntryState S(LibraryEntry e) => State(e.Id == applied ? TweakStatus.Applied : TweakStatus.NotApplied, changed: e.Id == items[3].Id ? DateTime.Now : null);
        List<LibraryEntry> By(LibrarySort s) => LibraryCatalog.Sort(items, s, e => e, S).ToList();
        Assert.Equal(applied, By(LibrarySort.AppliedFirst)[0].Id);
        Assert.NotEqual(applied, By(LibrarySort.NotAppliedFirst)[0].Id);
        Assert.Equal(items[3].Id, By(LibrarySort.RecentlyChanged)[0].Id);
        Assert.Equal(items.Max(e => Version.Parse(e.Since!)), Version.Parse(By(LibrarySort.RecentlyAdded)[0].Since!));
        Assert.True(By(LibrarySort.RecommendedFirst)[0].Tweak!.Recommended);
        Assert.Equal(items.Max(e => e.Risk), By(LibrarySort.RiskHighFirst)[0].Risk);
        Assert.StartsWith("system/", By(LibrarySort.Category)[0].Path);
        Assert.All(Enum.GetValues<LibrarySort>(), s => Assert.Equal(items.Count, By(s).Count));
    }

    [Fact]
    public void A_changed_definition_is_offered_as_an_update()
    {
        var t = Catalog.Find("privacy.advertising-id")!;
        var same = new TweakBackup { Intended = t.AllRegistryChanges().Select(c => c.ToString()).ToList() };
        Assert.False(LibraryCatalog.IsUpdated(t, same));
        Assert.False(LibraryCatalog.IsUpdated(t, null));
        Assert.False(LibraryCatalog.IsUpdated(t, new TweakBackup()));
        Assert.True(LibraryCatalog.IsUpdated(t, new TweakBackup { Intended = [@"HKCU\Software\Old = 1 (dword)"] }));
    }

    [Fact]
    public void Favorites_collections_and_recents_are_saved_and_reference_ids_only()
    {
        using var env = new TestEnv();
        var l = UserLibrary.Current;
        Assert.Empty(l.Favorites);
        l.SetFavorite("gaming.hags", true);
        var c = l.AddCollection("My Gaming Setup");
        Assert.Equal("My Gaming Setup (2)", l.AddCollection("My Gaming Setup").Name);
        l.SetInCollection(c.Id, "gaming.hags", true);
        l.SetInCollection(c.Id, "gaming.hags", true);
        for (var i = 0; i < 30; i++) l.Touch("t" + i % 25);
        l.AddSearch("ping"); l.AddSearch("PING"); l.AddSearch("x");
        Assert.Equal("t4", l.Recent[0].Id);
        Assert.Equal(UserLibrary.MaxRecent, l.Recent.Count);
        var saved = Infrastructure.Json.Load<UserLibrary>(Path.Combine(env.DataDir, "library.json"))!;
        Assert.Equal(["gaming.hags"], saved.Favorites);
        Assert.Equal(["gaming.hags"], saved.Collections[0].Items);
        Assert.Equal(["PING"], saved.Searches);
        l.DeleteCollection(c.Id);
        Assert.Single(l.Collections);
    }

    [Fact]
    public void Visited_pages_are_kept_once_newest_first_and_cleared_with_the_rest()
    {
        using var env = new TestEnv();
        var l = UserLibrary.Current;
        for (var i = 0; i < UserLibrary.MaxPages + 3; i++) l.TouchPage("p" + i);
        l.TouchPage("p5");
        Assert.Equal(UserLibrary.MaxPages, l.Pages.Count);
        Assert.Equal("p5", l.Pages[0]);
        Assert.Equal(l.Pages.Count, l.Pages.Distinct().Count());
        l.Touch("x");
        l.ClearRecent();
        Assert.Empty(l.Pages);
        Assert.Empty(l.Recent);
    }

    [Fact]
    public void A_damaged_library_file_starts_empty()
    {
        using var env = new TestEnv();
        File.WriteAllText(Path.Combine(env.DataDir, "library.json"), """{"favorites":null,"collections":[{"id":"","name":"x"},null],"recent":null}""");
        Assert.Empty(UserLibrary.Current.Favorites);
        Assert.Empty(UserLibrary.Current.Collections);
    }

    [Fact]
    public void Ten_thousand_items_filter_and_sort_quickly()
    {
        var many = Enumerable.Range(0, 10_000).Select(i => Entries[i % Entries.Count]).ToList();
        var s = State(TweakStatus.NotApplied);
        var t = System.Diagnostics.Stopwatch.StartNew();
        var found = LibraryCatalog.Sort(many.Where(e => LibraryCatalog.Matches(e, s, new() { Words = ["game"] })), LibrarySort.Category, e => e, _ => s).ToList();
        Assert.NotEmpty(found);
        Assert.True(t.ElapsedMilliseconds < 1500, $"{t.ElapsedMilliseconds} ms");
    }
}
