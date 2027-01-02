using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Amethyst.Core;
using Amethyst.Core.Elevation;
using Amethyst.Core.Library;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>One entry in the rail beside a list: a subcategory, or a set such as Favorites.</summary>
public sealed record RailNode(string Key, string Title, Func<LibraryEntry, bool> Contains, IReadOnlyList<RailNode> Children)
{
    /// <summary>A category from the taxonomy with its subcategories.</summary>
    public static RailNode From(TaxonomyNode n) => new(n.Path, n.Title, e => e.IsIn(n.Path), n.Children.Select(From).ToList());
    public IEnumerable<RailNode> All => Children.SelectMany(c => c.All).Prepend(this);
}

/// <summary>What a list page shows: which entries, how the rail divides them, and the filter it starts with.</summary>
public sealed record ListSpec(string Title, string Description, IReadOnlyList<LibraryEntry> Entries, IReadOnlyList<RailNode> Rail)
{
    /// <summary>The category the whole page is about; its name is left out of the headings.</summary>
    public string? Root { get; init; }
    public string AllLabel { get; init; } = "Everything";
    public string Filter { get; init; } = "all";
    /// <summary>Set on an app's own page.</summary>
    public TweakCategory? App { get; init; }
    /// <summary>Favorites, recently used and collections. The rail is rebuilt when they change.</summary>
    public bool IsLibrary { get; init; }
}

/// <summary>
/// A list of tweaks and tools with a rail of subcategories, search, filters and sorting. Used for every tweak
/// category, All Settings, Pending, Applied, Favorites and app modules; each shows the same items, never a copy. The
/// list is flat (headings are rows) and virtualized, so its cost depends on the window's height and not on how much
/// is in the catalog. Tweak state is read from the registry when the page opens; nothing is polled.
/// </summary>
public partial class TweaksPage : UserControl
{
    private readonly MainWindow _main;
    private readonly ListSpec _spec;
    private readonly TweakEngine _engine = new();
    private readonly List<LibraryItem> _all;
    /// <summary>The tweaks among <see cref="_all"/>.</summary>
    private readonly List<TweakItem> _items;
    private readonly Dictionary<string, RadioButton> _chips = new();
    private readonly Dictionary<string, (RailNode Node, FrameworkElement Row, RadioButton Button, TextBlock Count, Button? Toggle, string? Parent)> _rail = new();
    private readonly HashSet<string> _open = [];
    private LibraryFilter _filter = new();
    private LibrarySort _sort = LibrarySort.Category;
    private RailNode? _node;
    private string? _showId;
    private bool _loaded, _busy, _filling;
    private bool _read; // set once the PC has been read; until then the list would show every tweak as not applied

    private static readonly (string Key, string Label, string Tip)[] StatusNames =
    [
        ("all", "All", "Everything in this view"),
        ("todo", "Recommended", "Recommended tweaks that aren't fully in place on this PC"),
        ("applied", "Applied", "In place on this PC"),
        ("notApplied", "Not applied", "Not in place on this PC"),
        ("attention", "Needs attention", "Partly applied, or its values couldn't be read"),
        ("updated", "Update available", "Applied by an older version of Amethyst; this version's tweak sets different values"),
        ("restart", "Needs restart", "Takes effect after a restart, sign-out or Explorer restart"),
        ("unsupported", "Not available", "Not available on this PC or Windows build"),
        ("tools", "Tools", "Pages and Windows tools that are opened, not switched on or off"),
    ];

    private static readonly (LibrarySort Sort, string Label)[] SortNames =
    [
        (LibrarySort.Category, "Category"), (LibrarySort.Name, "Name"), (LibrarySort.RecommendedFirst, "Recommended first"), (LibrarySort.AppliedFirst, "Applied first"),
        (LibrarySort.NotAppliedFirst, "Not applied first"), (LibrarySort.RecentlyChanged, "Recently changed"), (LibrarySort.RecentlyAdded, "Recently added"),
        (LibrarySort.RiskLowFirst, "Lowest risk first"), (LibrarySort.RiskHighFirst, "Highest risk first"),
    ];

    public TweaksPage(MainWindow main, ListSpec spec)
    {
        InitializeComponent();
        _main = main;
        _spec = spec;
        TitleText.Text = spec.Title;
        DescriptionText.Text = spec.Description;
        PageContext.Decorate(HeaderText, spec.Title);
        _all = spec.Entries.Select(e => e.Tool != null ? (LibraryItem)new ToolItem(e) : new TweakItem(e)).ToList();
        _items = _all.OfType<TweakItem>().ToList();
        foreach (var i in _items)
        {
            i.PendingChanged += UpdatePendingBar;
            i.Opened += () => UserLibrary.Current.Touch(i.Entry.Id);
        }

        _filling = true;
        foreach (var (key, label, tip) in StatusNames)
        {
            if (key == "tools" && _all.Count == _items.Count) continue;
            var chip = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = "filter_" + GetHashCode(), Tag = key, Content = label, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            chip.Checked += (_, _) => { _filter = _filter with { Status = key }; Apply(); };
            _chips[key] = chip;
            Filters.Children.Add(chip);
        }
        _filter = _filter with { Status = _chips.ContainsKey(spec.Filter) ? spec.Filter : "all" };
        _chips[_filter.Status].IsChecked = true;
        foreach (var (sort, label) in SortNames) SortBox.Items.Add(new ComboBoxItem { Content = label, Tag = sort, IsSelected = sort == LibrarySort.Category });
        Fill(RiskBox, [("Any", null), ("Low", Risk.Safe), ("Moderate", Risk.Moderate), ("High", Risk.Advanced)]);
        Fill(CompatBox, [("Anything", CompatibilityFilter.Any), ("This PC", CompatibilityFilter.ThisPc), ("Windows 11", CompatibilityFilter.Windows11), ("Windows 10", CompatibilityFilter.Windows10)]);
        Fill(UndoBox, [("Any", null), ("Can be undone", true), ("One-time action", false)]);
        Fill(TagBox, [("Any", null), .. Tags.Sort(spec.Entries.SelectMany(e => e.Tags)).Select(t => (t, (object?)t))]);
        _filling = false;

        if (spec.Rail.Count > 0) BuildRail();
        else
        {
            RailColumn.Width = new GridLength(0);
            RailScroller.Visibility = Visibility.Collapsed;
            ListArea.Margin = new Thickness(24, 0, 24, 20);
        }
        // In a small window the list needs the room more than the rail does.
        if (spec.Rail.Count > 0) SizeChanged += (_, e) => { if (e.WidthChanged) RailColumn.Width = new GridLength(e.NewSize.Width < 840 ? 200 : 238); };
        RecommendedButton.Visibility = !spec.IsLibrary && _items.Any(i => i.IsRecommended && i.IsToggle) ? Visibility.Visible : Visibility.Collapsed;
        ExplorerButton.Visibility = !spec.IsLibrary && _items.Any(i => i.Tweak.Restart == RestartRequirement.Explorer) ? Visibility.Visible : Visibility.Collapsed;
        if (spec.App?.App is { } app) BuildAppBanner(spec.App, app);
        Apply();

        // Ctrl+F jumps to this page's search; Escape clears it.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
        };

        Loaded += async (_, _) =>
        {
            UserLibrary.Changed += OnLibraryChanged;
            if (_loaded) return;
            _loaded = true;
            await RefreshAsync();
            if (_showId != null) ScrollTo(_showId);
        };
        // A static event would otherwise keep every page ever opened alive.
        Unloaded += (_, _) => UserLibrary.Changed -= OnLibraryChanged;
    }

    private static void Fill(ComboBox box, IEnumerable<(string Label, object? Value)> options)
    {
        foreach (var (label, value) in options) box.Items.Add(new ComboBoxItem { Content = label, Tag = value });
        box.SelectedIndex = 0;
    }

    // ---------- Rail ----------

    private const string Everything = "";

    private void BuildRail()
    {
        Rail.Children.Clear();
        _rail.Clear();
        AddRailItem(new(Everything, _spec.AllLabel, _ => true, []), 0, null);
        void Add(RailNode n, int depth, string? parent)
        {
            // Nothing is listed that would open an empty list.
            if (!_spec.IsLibrary && !_all.Any(i => n.Contains(i.Entry) && !(i is TweakItem { IsRetired: true, ShowRetired: false }))) return;
            AddRailItem(n, depth, parent);
            foreach (var c in n.Children) Add(c, depth + 1, n.Key);
        }
        if (_spec.IsLibrary) _rail[Everything].Row.Visibility = Visibility.Collapsed;
        foreach (var n in _spec.IsLibrary ? LibraryRail() : _spec.Rail) Add(n, 0, null);
        if (_spec.IsLibrary)
        {
            var add = Layout.Button("New collection", "Ghost", (_, _) => NewCollection(null), "A list of your own, such as My Gaming Setup", "\uE710");
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Margin = new Thickness(0, 8, 0, 0);
            Rail.Children.Add(add);
        }
        var select = _node != null && _rail.ContainsKey(_node.Key) ? _node.Key : _spec.IsLibrary ? "favorites" : Everything;
        _rail[select].Button.IsChecked = true;
        ShowOpenRows();
    }

    private void AddRailItem(RailNode node, int depth, string? parent)
    {
        var count = new TextBlock { FontSize = 12, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(count);
        row.Children.Add(new TextBlock { Text = node.Title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6 + depth * 14, 0, 8, 0) });
        var rb = new RadioButton { Style = (Style)FindResource("RailItem"), Content = row, GroupName = "rail_" + GetHashCode(), ToolTip = node.Title };
        ToolTipService.SetInitialShowDelay(rb, 600);
        System.Windows.Automation.AutomationProperties.SetName(rb, node.Title);
        rb.Checked += (_, _) =>
        {
            _node = node.Key == Everything ? null : node;
            if (node.Children.Count > 0) _open.Add(node.Key);
            for (var p = parent; p != null; p = _rail[p].Parent) _open.Add(p);
            ShowOpenRows();
            Apply();
        };
        var g = new Grid();
        g.Children.Add(rb);
        Button? toggle = null;
        if (node.Children.Any(c => _all.Any(i => c.Contains(i.Entry))))
        {
            toggle = new Button { Style = (Style)FindResource("IconButton"), Width = 18, Height = 26, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(depth * 14, 0, 0, 2), Content = "\uE76C", ToolTip = "Show or hide its subcategories" };
            System.Windows.Documents.TextElement.SetFontSize(toggle, 9);
            System.Windows.Automation.AutomationProperties.SetName(toggle, node.Title + ", subcategories");
            toggle.Click += (_, _) => { if (!_open.Remove(node.Key)) _open.Add(node.Key); ShowOpenRows(); };
            g.Children.Add(toggle);
        }
        _rail[node.Key] = (node, g, rb, count, toggle, parent);
        Rail.Children.Add(g);
    }

    /// <summary>Shows a row when everything above it is expanded.</summary>
    private void ShowOpenRows()
    {
        foreach (var (key, r) in _rail)
        {
            if (key == Everything) continue;
            var visible = true;
            for (var p = r.Parent; p != null && visible; p = _rail.TryGetValue(p, out var up) ? up.Parent : null) visible = _open.Contains(p);
            r.Row.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
            if (r.Toggle != null) r.Toggle.Content = _open.Contains(key) ? "\uE70D" : "\uE76C";
        }
    }

    private void SelectNode(string? key)
    {
        if (_rail.TryGetValue(key ?? Everything, out var r)) r.Button.IsChecked = true;
    }

    // ---------- Filtering ----------

    private bool Shows(LibraryItem i, LibraryFilter f, RailNode? node) => (node == null || node.Contains(i.Entry)) && LibraryCatalog.Matches(i.Entry, i.Known, f);

    /// <summary>Rebuilds the visible rows from the filter, sort order and rail selection.</summary>
    private void Apply()
    {
        if (_filling) return;
        var path = _node is { } n && Taxonomy.Find(n.Key) != null ? n.Key : _spec.Root;
        var recent = _node?.Key == "recent";
        IEnumerable<LibraryItem> matching = _all.Where(i => Shows(i, _filter, _node));
        // Recently used keeps its own order unless another one is picked.
        var shown = recent && _sort == LibrarySort.Category
            ? matching.OrderBy(i => UserLibrary.Current.Recent.FindIndex(r => r.Id == i.Entry.Id)).ToList()
            : LibraryCatalog.Sort(matching, _sort, i => i.Entry, i => i.Known, path).ToList();
        var grouped = _sort == LibrarySort.Category && !recent;
        var rows = new List<object>(shown.Count + 16);
        if (grouped)
        {
            // Whole main categories as headings while everything is shown; subcategories once one is picked.
            string Heading(LibraryItem i) => path == null ? Taxonomy.Breadcrumb(Taxonomy.Root(i.Entry.Path)) : Taxonomy.Breadcrumb(i.Entry.PathWithin(path), includeRoot: false) is var t && _spec.Root is { } r && r.Contains('/') && t.StartsWith(Taxonomy.Find(r)!.Title + " › ") ? t[(Taxonomy.Find(r)!.Title.Length + 3)..] : t;
            foreach (var g in shown.GroupBy(Heading))
            {
                rows.Add(new GroupRow(g.Key, g.Count()));
                rows.AddRange(g);
            }
        }
        else rows.AddRange(shown);
        foreach (var i in shown) i.ShowPlace = !grouped || _spec.IsLibrary;
        List.ItemsSource = _read ? rows : null;

        ListPanel.Visibility = shown.Count == 0 || !_read ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = shown.Count == 0 || !_read ? Visibility.Visible : Visibility.Collapsed;
        ShowEmptyText(shown.Count);
        ShowCollectionActions();
        ClearFilters.Visibility = _filter.Extra > 0 ? Visibility.Visible : Visibility.Collapsed;
        FilterToggle.Content = _filter.Extra > 0 ? $"Filters ({_filter.Extra} on)" : "Filters";
        UpdateCounts();
    }

    private void ShowEmptyText(int shown)
    {
        EmptyAction.Visibility = Visibility.Collapsed;
        if (!_read)
        {
            EmptyGlyph.Text = "\uE895";
            EmptyText.Text = "Reading the current state of each tweak from this PC…";
            return;
        }
        if (shown > 0) return;
        void Offer(string glyph, string text, string? action = null)
        {
            EmptyGlyph.Text = glyph;
            EmptyText.Text = text;
            if (action == null) return;
            EmptyAction.Content = action;
            EmptyAction.Visibility = Visibility.Visible;
        }
        if (_filter.Words.Count > 0) Offer("\uE721", $"Nothing here matches \"{SearchBox.Text.Trim()}\".", "Search everywhere");
        else if (_filter.Extra > 0) Offer("\uE71C", "Nothing in this view matches the filters.", "Clear filters");
        else if (_node?.Key == "favorites") Offer("\uE734", "No favorites yet. Select the star on any setting to keep it here.", "Browse all tweaks");
        else if (_node?.Key == "recent") Offer("\uE81C", "Settings you open or change appear here.", "Browse all tweaks");
        else if (_node?.Key.StartsWith("collection:", StringComparison.Ordinal) == true) Offer("\uE8FD", "This collection is empty. Open a setting anywhere and choose Add to collection.", "Browse all tweaks");
        else if (_filter.Status == "todo") Offer("\uE73E", _node == null ? "Nothing pending. Every recommended tweak is applied on this PC." : "Nothing pending in this category.");
        else Offer("\uE71C", "Nothing in this view matches the filter.", "Show all");
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_filter.Words.Count > 0) _main.OpenSearch(SearchBox.Text.Trim());
        else if (_filter.Extra > 0) ClearFilters_Click(sender, e);
        else if (_spec.IsLibrary) _main.Navigate("tweaks");
        else _chips["all"].IsChecked = true;
    }

    private void UpdateCounts()
    {
        if (!_read) return; // counts before the first read would all say "not applied"
        foreach (var (key, label, _) in StatusNames)
        {
            if (!_chips.TryGetValue(key, out var chip)) continue;
            var n = _all.Count(i => Shows(i, _filter with { Status = key }, _node));
            chip.Content = n > 0 || key == "all" ? $"{label}  {n}" : label;
            // These only matter when something is in them.
            if (key is "attention" or "unsupported" or "updated" or "restart" or "tools") chip.Visibility = n > 0 || _filter.Status == key ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var r in _rail.Values)
        {
            var node = r.Node.Key == Everything ? null : r.Node;
            var shown = _all.Count(i => Shows(i, _filter, node));
            r.Count.Text = shown > 0 ? shown.ToString() : "";
            r.Count.ToolTip = "Shown with the current filter";
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _filter = _filter with { Words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries) };
        Apply();
    }

    private void Sort_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling || SortBox.SelectedItem is not ComboBoxItem { Tag: LibrarySort sort }) return;
        _sort = sort;
        Apply();
    }

    private void FilterToggle_Changed(object sender, RoutedEventArgs e) => MoreFilters.Visibility = FilterToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;

    private void Filter_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_filling) return;
        static object? Value(ComboBox b) => (b.SelectedItem as ComboBoxItem)?.Tag;
        _filter = _filter with { Risk = (Risk?)Value(RiskBox), Compatibility = (CompatibilityFilter)(Value(CompatBox) ?? CompatibilityFilter.Any), Reversible = (bool?)Value(UndoBox), Tag = (string?)Value(TagBox) };
        Apply();
    }

    private void ClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _filling = true;
        foreach (var b in new[] { RiskBox, CompatBox, UndoBox, TagBox }) b.SelectedIndex = 0;
        _filling = false;
        Filter_Changed(sender, null!);
    }

    /// <summary>
    /// Shows one item (from search or the dashboard): clears the filters, opens its details and scrolls to it. A
    /// category path picks that place in the rail instead.
    /// </summary>
    public void ShowItem(string id)
    {
        if (_rail.ContainsKey(id)) { SelectNode(id); return; }
        var item = _all.FirstOrDefault(i => i.Entry.Id == id);
        if (item == null) return;
        SearchBox.Text = "";
        ClearFilters_Click(this, new RoutedEventArgs());
        _chips["all"].IsChecked = true;
        // Show just its subcategory: the user sees it among its neighbours.
        if (_rail.Count > 0) SelectNode(_rail.ContainsKey(item.Entry.Path) ? item.Entry.Path : null);
        foreach (var i in _all) i.Highlighted = false;
        if (item is TweakItem t) t.Expanded = true;
        item.Highlighted = true;
        _showId = id;
        if (_loaded) ScrollTo(id);
    }

    /// <summary>Opens the page on one tag, from a tag link.</summary>
    public void ShowTag(string tag)
    {
        FilterToggle.IsChecked = true;
        TagBox.SelectedItem = TagBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == tag);
    }

    private void ScrollTo(string id) => Dispatcher.BeginInvoke(() =>
    {
        if (List.ItemsSource is not List<object> rows) return;
        var index = rows.FindIndex(r => r is LibraryItem i && i.Entry.Id == id);
        // The row may not exist yet: the panel makes only those on screen.
        if (index >= 0 && Descendant<VirtualizingStackPanel>(List) is { } panel) panel.BringIndexIntoViewPublic(index);
    }, System.Windows.Threading.DispatcherPriority.Loaded);

    private static T? Descendant<T>(DependencyObject d) where T : DependencyObject
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(d); i++)
        {
            var c = System.Windows.Media.VisualTreeHelper.GetChild(d, i);
            if (c is T t) return t;
            if (Descendant<T>(c) is { } found) return found;
        }
        return null;
    }

    // ---------- Favorites and collections ----------

    private static List<RailNode> LibraryRail()
    {
        var l = UserLibrary.Current;
        return
        [
            new("favorites", "Favorites", e => l.IsFavorite(e.Id), []),
            new("recent", "Recently used", e => l.Recent.Any(r => r.Id == e.Id), []),
            .. l.Collections.Select(c => new RailNode("collection:" + c.Id, c.Name, e => c.Items.Contains(e.Id), [])),
        ];
    }

    private void OnLibraryChanged()
    {
        foreach (var i in _all) i.SyncFavorite();
        if (!_spec.IsLibrary) return;
        BuildRail();
        Apply();
    }

    /// <summary>Rename, delete and save as profile, above a collection's list.</summary>
    private void ShowCollectionActions()
    {
        if (!_spec.IsLibrary) return;
        ExtraSection.Content = null;
        var l = UserLibrary.Current;
        var buttons = new WrapPanel { Margin = new Thickness(-8, 0, 0, 10) };
        if (_node?.Key == "recent" && l.Recent.Count > 0)
            buttons.Children.Add(Layout.Button("Clear recently used", "Secondary", (_, _) => l.ClearRecent(), "Also clears recent searches"));
        if (_node?.Key.StartsWith("collection:", StringComparison.Ordinal) == true && l.Collections.FirstOrDefault(c => "collection:" + c.Id == _node.Key) is { } collection)
        {
            var tweaks = collection.Items.Select(LibraryCatalog.Find).Where(e => e?.Tweak is { Kind: TweakKind.Toggle, Retired: false }).Select(e => e!.Id).ToList();
            var save = Layout.Button("Save as profile", "Secondary", (_, _) =>
            {
                try { TweakProfiles.Save(TweakProfiles.Create(collection.Name, $"{tweaks.Count} tweaks from the collection {collection.Name}.", tweaks)); }
                catch (Exception ex) { Dialog.Show(_main, "The profile couldn't be saved", ex.Message, DialogKind.Error); return; }
                Dialog.Show(_main, "Profile saved", $"\"{collection.Name}\" is under Profiles, where you can review and apply it as a whole. Nothing has been applied.", DialogKind.Success);
            }, "Make a profile from its tweaks, to apply them together or export them");
            save.IsEnabled = tweaks.Count > 0;
            buttons.Children.Add(save);
            buttons.Children.Add(Layout.Button("Rename", "Secondary", (_, _) =>
            {
                if (Dialog.Prompt(_main, "Rename collection", "Name:", collection.Name) is { } name) l.RenameCollection(collection.Id, name);
            }));
            buttons.Children.Add(Layout.Button("Delete collection", "Danger", (_, _) =>
            {
                if (Dialog.Confirm(_main, $"Delete the collection \"{collection.Name}\"?", "Only the list is deleted. The settings in it stay as they are.", "Delete", DialogKind.Warning)) l.DeleteCollection(collection.Id);
            }));
        }
        if (buttons.Children.Count > 0) ExtraSection.Content = buttons;
    }

    private void NewCollection(string? firstItem)
    {
        var name = Dialog.Prompt(_main, "New collection", "Name it after what it's for, such as My Gaming Setup, My Network Settings or My Laptop Configuration.", "My Gaming Setup", "Create");
        if (string.IsNullOrWhiteSpace(name)) return;
        var c = UserLibrary.Current.AddCollection(name);
        if (firstItem != null) UserLibrary.Current.SetInCollection(c.Id, firstItem, true);
        else SelectNode("collection:" + c.Id);
    }

    private void Collect_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is not LibraryItem item) return;
        var menu = new ContextMenu();
        foreach (var c in UserLibrary.Current.Collections)
        {
            var collection = c;
            var entry = new MenuItem { Header = new TextBlock { Text = c.Name }, IsCheckable = true, IsChecked = c.Items.Contains(item.Entry.Id) };
            entry.Click += (_, _) => UserLibrary.Current.SetInCollection(collection.Id, item.Entry.Id, entry.IsChecked);
            menu.Items.Add(entry);
        }
        var add = new MenuItem { Header = "New collection…" };
        add.Click += (_, _) => NewCollection(item.Entry.Id);
        menu.Items.Add(add);
        if (sender is Button b) { menu.PlacementTarget = b; menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom; }
        menu.IsOpen = true;
    }

    private void Tag_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is string tag) _main.OpenTag(tag);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.Tag is ToolItem item) _main.OpenTool(item.Tool);
    }

    // ---------- App banner ----------

    private void BuildAppBanner(TweakCategory module, AppModule app)
    {
        AppBanner.Visibility = Visibility.Visible;
        var installed = app.DetectPaths.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
        AppDot.Fill = installed != null ? Brushes2.Ok : Brushes2.Muted;
        AppStatus.Text = installed != null ? $"{app.Name} is installed" : $"{app.Name} was not found on this PC. Settings can still be set and apply once it is installed.";
        AppNote.Text = string.Join(" ", new[] { app.RestartHint, app.PolicyNote }.Where(s => !string.IsNullOrWhiteSpace(s)));
        foreach (var preset in module.Presets)
        {
            var b = new Button { Content = "Preset: " + preset.Name, Style = (Style)FindResource("Secondary"), Margin = new Thickness(0, 0, 8, 0), ToolTip = preset.Description + " Nothing changes until you apply." };
            var p = preset;
            b.Click += (_, _) =>
            {
                // A preset only switches things on; anything else you set stays as it is.
                foreach (var i in _items.Where(i => i.CanToggle && p.Tweaks.Contains(i.Tweak.Id))) i.Desired = true;
            };
            PresetPanel.Children.Add(b);
        }
        var clear = new Button { Content = "Restore all defaults", Style = (Style)FindResource("Ghost"), ToolTip = "Switch off every tweak on this page. Nothing changes until you apply." };
        clear.Click += (_, _) => { foreach (var i in _items.Where(i => i.CanToggle)) i.Desired = false; };
        PresetPanel.Children.Add(clear);
    }

    // ---------- State ----------

    public async Task RefreshAsync()
    {
        var (states, backups) = await Task.Run(() => (_items.Select(i => _engine.Evaluate(i.Tweak)).ToList(), BackupStore.All()));
        for (var n = 0; n < _items.Count; n++)
        {
            var backup = backups.GetValueOrDefault(_items[n].Tweak.Id);
            _items[n].HasBackup = backup != null;
            _items[n].Changed = backup?.Captured;
            _items[n].Updated = states[n].Status is TweakStatus.NotApplied or TweakStatus.Partial && LibraryCatalog.IsUpdated(_items[n].Tweak, backup);
            _items[n].State = states[n];
        }
        var first = !_read;
        _read = true;
        if (first && _spec.Rail.Count > 0) BuildRail(); // a retired tweak still in place adds its subcategory
        Apply();
        if (first) Motion.Reveal(ListPanel, 120);
        UpdatePendingBar();
        // The views over everything count what the dashboard counts, so they keep the sidebar count current.
        if (_spec.Root == null && _spec.App == null) _main.SetPending(TweakRunner.Count(_items.Select(i => (i.Tweak, i.State))).Todo);
    }

    private void UpdatePendingBar()
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        var was = PendingBar.Visibility == Visibility.Visible;
        PendingBar.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pending.Count == 0) return;
        if (!was) Motion.Reveal(PendingBar);
        var apply = pending.Count(i => i.Desired);
        var undo = pending.Count - apply;
        PendingText.Text = $"{pending.Count} change{(pending.Count == 1 ? "" : "s")} staged: " +
                           string.Join(", ", new[] { apply > 0 ? $"{apply} to apply" : null, undo > 0 ? $"{undo} to revert" : null }.Where(s => s != null));
        var restart = Jobs.RestartNote(pending.Select(i => i.Tweak));
        PendingHint.Text = (pending.Any(i => i.NeedsAdmin) ? "Windows will ask for administrator permission." : "No administrator rights needed.") + (restart.Length > 0 ? "  " + restart : "");
        ApplyButton.Content = pending.Count == 1 ? "Apply change" : $"Apply {pending.Count} changes";
    }

    private void Recommended_Click(object sender, RoutedEventArgs e)
    {
        var n = 0;
        foreach (var i in _items.Where(i => i.CanToggle && i.IsRecommended && !i.Desired && Shows(i, _filter, _node))) { i.Desired = true; n++; }
        if (n == 0) Dialog.Show(_main, "Nothing to select", "Every recommended tweak in this view is already applied or selected.");
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Desired = i.IsApplied;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        // A retired tweak is only ever undone, never applied.
        await Run(pending.Where(i => i.Desired && !i.IsRetired).Select(i => i.Tweak).ToList(), pending.Where(i => !i.Desired).Select(i => i.Tweak).ToList());
    }

    private void Source_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is string url) Native.Open(url);
    }

    private async void ApplyNow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is TweakItem item) await Run([item.Tweak], []);
    }

    private async void RevertNow_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is TweakItem item) await Run([], [item.Tweak]);
    }

    private async Task Run(IReadOnlyList<Tweak> apply, IReadOnlyList<Tweak> undo)
    {
        if (_busy) return;
        SetBusy(true);
        try
        {
            if (!await TweakRunner.RunAsync(_main, _spec.Title, apply, undo, await Task.Run(AppliedIds))) return;
            foreach (var t in apply.Concat(undo)) UserLibrary.Current.Touch(t.Id);
            await RefreshAsync();
        }
        finally { SetBusy(false); }
    }

    /// <summary>Every applied tweak, not just those on this page, so a conflict with another category is noticed.</summary>
    private List<string> AppliedIds() => LibraryCatalog.All.Where(e => e.Tweak is { Kind: TweakKind.Toggle } && _engine.Evaluate(e.Tweak).Status == TweakStatus.Applied).Select(e => e.Id).ToList();

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not TweakItem item || _busy) return;
        var t = item.Tweak;
        var message = t.Confirm ?? $"{t.Description}\n\n{t.Impact}";
        if (!Dialog.Confirm(_main, t.Name, message, "Run", t.Risk == Risk.Safe ? DialogKind.Question : DialogKind.Warning, [string.Join("\n", t.Steps.Select(s => s.Describe()))])) return;
        SetBusy(true);
        try
        {
            UserLibrary.Current.Touch(t.Id);
            var job = new ActionJob { Title = t.Name, TweakId = t.Id };
            var result = await Jobs.RunAsync(_main, job, t.RequiresAdmin, false);
            if (result == null) return;
            var outcome = result.AllSucceeded ? Amethyst.Core.Infrastructure.OperationOutcome.Success : result.Results.Any(r => r.Success) ? Amethyst.Core.Infrastructure.OperationOutcome.Partial : Amethyst.Core.Infrastructure.OperationOutcome.Failed;
            Amethyst.Core.Infrastructure.OperationHistory.Add(_spec.Title, job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
            Jobs.ShowResults(_main, job.Title, result);
        }
        finally
        {
            await RefreshAsync();
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        _busy = busy;
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        List.IsEnabled = !busy;
        ApplyButton.IsEnabled = DiscardButton.IsEnabled = RecommendedButton.IsEnabled = !busy;
        if (busy) ApplyButton.Content = "Applying…"; else UpdatePendingBar();
    }

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(_main, "Restart Explorer?", "The taskbar and open File Explorer windows will close and reopen. Unsaved work in other apps is not affected.", "Restart Explorer")) return;
        ExplorerButton.IsEnabled = false;
        try
        {
            var r = await Elevated.RunAsync(new CommandJob { Title = "Restart Explorer", Kind = "restartExplorer" }, needsAdmin: false);
            if (!r.AllSucceeded) Jobs.ShowResults(_main, "Restart Explorer", r);
        }
        finally { ExplorerButton.IsEnabled = true; }
    }
}
