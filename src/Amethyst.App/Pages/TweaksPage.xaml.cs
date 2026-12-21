using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Amethyst.Core.Elevation;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// Tweak manager for one or more definition files: the Tweaks view (every Windows category, maintenance and the
/// installed app modules), its Pending Changes and Applied views, and each app module's own page. Search, status
/// filters and the category rail narrow the list. Switches stage changes that are applied together, so several
/// changes share one administrator prompt and one restore point; each tweak's details also offer Apply now /
/// Revert now for just that one. Every status comes from reading the PC (TweakEngine.Evaluate), never from what
/// was clicked.
/// </summary>
public partial class TweaksPage : UserControl
{
    private readonly MainWindow _main;
    private readonly string _area;
    private readonly IReadOnlyList<TweakCategory> _categories;
    private readonly List<TweakItem> _items;
    private readonly TweakEngine _engine = new();
    private readonly ListCollectionView _view;
    private readonly Dictionary<string, RadioButton> _chips = new();
    private readonly Dictionary<string, (RadioButton Button, TextBlock Count)> _rail = new();
    private string _filter = "all";
    private string? _category;
    private string[] _words = [];
    private string? _showId;
    private bool _loaded;
    private bool _busy;
    private bool _read; // set once the PC has been read; until then the list would show every tweak as not applied

    private static readonly (string Key, string Label, string Tip)[] FilterNames =
    [
        ("all", "All", "Every tweak in this view"),
        ("todo", "Recommended", "Recommended tweaks that aren't fully in place on this PC"),
        ("applied", "Applied", "In place on this PC"),
        ("notApplied", "Not applied", "Not in place on this PC"),
        ("attention", "Needs attention", "Partly applied, or its values couldn't be read"),
        ("restart", "Needs restart", "Takes effect after a restart, sign-out or Explorer restart"),
        ("unsupported", "Not available", "Not available on this PC or Windows build"),
    ];

    /// <summary>An app module page (one definition file).</summary>
    public TweaksPage(MainWindow main, TweakCategory category) : this(main, category.Title, category.Description, [category]) { }

    public TweaksPage(MainWindow main, string title, string description, IReadOnlyList<TweakCategory> categories, string initialFilter = "all")
    {
        InitializeComponent();
        _main = main;
        _categories = categories;
        _area = title;
        TitleText.Text = title;
        DescriptionText.Text = description;
        PageContext.Decorate(HeaderText, title);
        _items = categories.SelectMany(c => c.Tweaks).Select(t => new TweakItem(t)).ToList();
        foreach (var i in _items) i.PendingChanged += UpdatePendingBar;

        _view = new ListCollectionView(_items) { Filter = o => o is TweakItem i && Matches(i) };
        List.ItemsSource = _view;

        foreach (var (key, label, tip) in FilterNames)
        {
            var chip = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = "filter_" + GetHashCode(), Tag = key, Content = label, ToolTip = tip };
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            chip.Checked += (_, _) => { _filter = key; ApplyFilter(); };
            _chips[key] = chip;
            Filters.Children.Add(chip);
        }
        _filter = _chips.ContainsKey(initialFilter) ? initialFilter : "all";
        _chips[_filter].IsChecked = true;

        if (categories.Count > 1) BuildRail();
        else
        {
            RailColumn.Width = new GridLength(0);
            RailScroller.Visibility = Visibility.Collapsed;
            Scroller.Padding = new Thickness(28, 0, 28, 28);
        }

        var isActions = _items.All(i => i.IsAction);
        RecommendedButton.Visibility = isActions || !_items.Any(i => i.IsRecommended) ? Visibility.Collapsed : Visibility.Visible;
        ExplorerButton.Visibility = _items.Any(i => i.Tweak.Restart == RestartRequirement.Explorer) ? Visibility.Visible : Visibility.Collapsed;
        if (categories.Count == 1 && categories[0].Id == "network") ExtraSection.Content = NetworkPointer();
        if (categories.Count == 1 && categories[0].App != null) BuildAppBanner(categories[0].App!);
        ApplyFilter();

        // Ctrl+F jumps to this page's search; Escape clears it.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
            else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocused && SearchBox.Text.Length > 0) { SearchBox.Clear(); e.Handled = true; }
        };

        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await RefreshAsync();
            if (_showId != null) ScrollTo(_showId);
        };
    }

    // ---------- Category rail ----------

    private void BuildRail()
    {
        AddRailItem(null, "All categories");
        foreach (var c in _categories) AddRailItem(c.Id, c.Title);
        _rail[""].Button.IsChecked = true;
    }

    private void AddRailItem(string? id, string title)
    {
        var count = new TextBlock { FontSize = 12, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center };
        var row = new DockPanel();
        DockPanel.SetDock(count, Dock.Right);
        row.Children.Add(count);
        row.Children.Add(new TextBlock { Text = title, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var rb = new RadioButton { Style = (Style)FindResource("RailItem"), Content = row, GroupName = "rail_" + GetHashCode(), ToolTip = title };
        System.Windows.Automation.AutomationProperties.SetName(rb, title);
        rb.Checked += (_, _) => { _category = id; ApplyFilter(); UpdateCounts(); };
        _rail[id ?? ""] = (rb, count);
        Rail.Children.Add(rb);
    }

    private void SelectCategory(string? id)
    {
        if (_rail.TryGetValue(id ?? "", out var r)) r.Button.IsChecked = true;
    }

    // ---------- Filtering ----------

    private bool Matches(TweakItem i, string? filter = null, bool ignoreCategory = false)
    {
        if (!ignoreCategory && _category != null && i.CategoryId != _category) return false;
        // Retired tweaks only appear while they are still applied on this PC, so they can be undone.
        if (i.IsRetired && !i.ShowRetired) return false;
        var s = i.State.Status;
        var ok = (filter ?? _filter) switch
        {
            "applied" => i.IsToggle && s == TweakStatus.Applied,
            "notApplied" => i.IsToggle && s is TweakStatus.NotApplied or TweakStatus.Partial,
            "todo" => TweakRunner.IsTodo(i.Tweak, i.State),
            "recommended" => i.IsRecommended,
            "attention" => s is TweakStatus.Partial or TweakStatus.Error,
            "restart" => i.RequiresRestart,
            "unsupported" => s == TweakStatus.Unavailable,
            _ => true,
        };
        if (!ok) return false;
        if (_words.Length == 0) return true;
        var text = $"{i.Name} {i.Description} {i.Impact} {i.CategoryTitle}";
        return _words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private void ApplyFilter()
    {
        _view.GroupDescriptions.Clear();
        if (_categories.Count > 1 && _category == null) _view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(TweakItem.CategoryTitle)));
        _view.Refresh();
        var shown = _view.Count;
        ListPanel.Visibility = shown == 0 || !_read ? Visibility.Collapsed : Visibility.Visible;
        EmptyState.Visibility = shown == 0 || !_read ? Visibility.Visible : Visibility.Collapsed;
        EmptyAction.Visibility = Visibility.Collapsed;
        if (!_read)
        {
            EmptyGlyph.Text = "\uE895";
            EmptyText.Text = "Reading the current state of each tweak from this PC…";
        }
        else if (shown == 0)
        {
            if (_words.Length > 0)
            {
                EmptyGlyph.Text = "";
                EmptyText.Text = $"Nothing here matches \"{SearchBox.Text.Trim()}\".";
                EmptyAction.Content = "Clear search";
                EmptyAction.Visibility = Visibility.Visible;
            }
            else if (_filter == "todo")
            {
                EmptyGlyph.Text = "";
                EmptyText.Text = _category == null ? "Nothing pending. Every recommended tweak is applied on this PC." : "Nothing pending in this category.";
            }
            else
            {
                EmptyGlyph.Text = "";
                EmptyText.Text = "Nothing in this view matches the filter.";
                EmptyAction.Content = "Show all";
                EmptyAction.Visibility = Visibility.Visible;
            }
        }
        // The Network category points to the Network section, where DNS and adapter settings live.
        if (_categories.Count > 1)
        {
            var network = _category == "network";
            if (network && ExtraSection.Content == null) ExtraSection.Content = NetworkPointer();
            else if (!network) ExtraSection.Content = null;
        }
    }

    /// <summary>
    /// Shown with the Network tweaks: these are Windows-wide registry settings, while DNS servers, TCP/IP and adapter
    /// settings have their own pages (with per-change history and undo) in the Network section.
    /// </summary>
    private UIElement NetworkPointer()
    {
        var links = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var (key, label) in new[] { ("netdns", "DNS"), ("nettcp", "TCP/IP"), ("netprofiles", "Network Profiles") })
        {
            var link = new Button { Content = label, Style = (Style)FindResource("Link"), Margin = new Thickness(12, 0, 0, 0), ToolTip = $"Open {label}" };
            link.Click += (_, _) => _main.Navigate(key);
            links.Children.Add(link);
        }
        return new Border
        {
            Margin = new Thickness(0, 0, 0, 24),
            Child = Layout.Notice("DNS servers, TCP/IP and network adapter settings are on the Network pages in the sidebar, where every change is recorded and can be undone. The tweaks below are Windows-wide.", Tone.Neutral, links),
        };
    }

    private void EmptyAction_Click(object sender, RoutedEventArgs e)
    {
        if (_words.Length > 0) SearchBox.Clear();
        else _chips["all"].IsChecked = true;
    }

    private void UpdateCounts()
    {
        if (!_read) return; // counts before the first read would all say "not applied"
        foreach (var (key, label, _) in FilterNames)
        {
            var n = _items.Count(i => Matches(i, key));
            _chips[key].Content = n > 0 || key == "all" ? $"{label}  {n}" : label;
            // These two only matter when something is in them.
            if (key is "attention" or "unsupported") _chips[key].Visibility = n > 0 || _filter == key ? Visibility.Visible : Visibility.Collapsed;
        }
        foreach (var (id, (_, count)) in _rail)
        {
            var inCat = _items.Where(i => id.Length == 0 || i.CategoryId == id).ToList();
            var todo = inCat.Count(i => TweakRunner.IsTodo(i.Tweak, i.State));
            count.Text = todo > 0 ? todo.ToString() : inCat.Count(i => Matches(i, null, ignoreCategory: true)).ToString();
            count.Foreground = todo > 0 ? Brushes2.Accent : Brushes2.Muted;
            count.FontWeight = todo > 0 ? FontWeights.SemiBold : FontWeights.Normal;
            count.ToolTip = todo > 0 ? $"{todo} recommended not applied" : "Shown with the current filter";
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ApplyFilter();
        UpdateCounts();
    }

    /// <summary>
    /// Shows one tweak (from search or the dashboard): clears the filters, opens its details and scrolls to it.
    /// An id of "category:x" picks that category instead.
    /// </summary>
    public void ShowTweak(string id)
    {
        if (id.StartsWith("category:", StringComparison.Ordinal))
        {
            SelectCategory(id["category:".Length..]);
            return;
        }
        var item = _items.FirstOrDefault(i => i.Tweak.Id == id);
        if (item == null) return;
        SearchBox.Text = "";
        _chips["all"].IsChecked = true;
        // Show just its category: the user sees the tweak among its neighbours, and the list isn't grouped.
        if (_categories.Count > 1) SelectCategory(item.CategoryId);
        foreach (var i in _items) i.Highlighted = false;
        item.Expanded = true;
        item.Highlighted = true;
        _showId = id;
        if (_loaded) ScrollTo(id);
    }

    /// <summary>Opens the page on one status filter (e.g. "attention" from the dashboard).</summary>
    public void ShowFilter(string key)
    {
        if (_chips.TryGetValue(key, out var chip)) chip.IsChecked = true;
    }

    private void ScrollTo(string id)
    {
        var item = _items.FirstOrDefault(i => i.Tweak.Id == id);
        if (item == null) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (List.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement row)
                row.BringIntoView(new Rect(0, -40, row.ActualWidth, row.ActualHeight + 80));
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    // ---------- App banner ----------

    private void BuildAppBanner(AppModule app)
    {
        AppBanner.Visibility = Visibility.Visible;
        var installed = app.DetectPaths.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
        AppDot.Fill = installed != null ? Brushes2.Ok : Brushes2.Muted;
        AppStatus.Text = installed != null ? $"{app.Name} is installed" : $"{app.Name} was not found on this PC. Settings can still be set and apply once it is installed.";
        AppNote.Text = string.Join(" ", new[] { app.RestartHint, app.PolicyNote }.Where(s => !string.IsNullOrWhiteSpace(s)));
        foreach (var preset in _categories[0].Presets)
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
            _items[n].HasBackup = backups.ContainsKey(_items[n].Tweak.Id);
            _items[n].State = states[n];
        }
        var first = !_read;
        _read = true;
        ApplyFilter();
        if (first) Motion.Reveal(ListPanel, 120);
        UpdateCounts();
        UpdatePendingBar();
        // The multi-category views cover what the dashboard counts, so they keep the sidebar count current.
        if (_categories.Count > 1)
        {
            _main.SetPending(TweakRunner.Count(_items.Select(i => (i.Tweak, i.State))).Todo);
        }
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
        foreach (var i in _items.Where(i => i.CanToggle && i.IsRecommended && !i.Desired && Matches(i))) { i.Desired = true; n++; }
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
            if (!await TweakRunner.RunAsync(_main, _area, apply, undo, _items.Where(i => i.IsApplied).Select(i => i.Tweak.Id))) return;
            await RefreshAsync();
        }
        finally { SetBusy(false); }
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not TweakItem item || _busy) return;
        var t = item.Tweak;
        var message = t.Confirm ?? $"{t.Description}\n\n{t.Impact}";
        if (!Dialog.Confirm(_main, t.Name, message, "Run", t.Risk == Risk.Safe ? DialogKind.Question : DialogKind.Warning, [string.Join("\n", t.Steps.Select(s => s.Describe()))])) return;
        SetBusy(true);
        try
        {
            var job = new ActionJob { Title = t.Name, TweakId = t.Id };
            var result = await Jobs.RunAsync(_main, job, t.RequiresAdmin, false);
            if (result == null) return;
            var outcome = result.AllSucceeded ? Amethyst.Core.Infrastructure.OperationOutcome.Success : result.Results.Any(r => r.Success) ? Amethyst.Core.Infrastructure.OperationOutcome.Partial : Amethyst.Core.Infrastructure.OperationOutcome.Failed;
            Amethyst.Core.Infrastructure.OperationHistory.Add(_area, job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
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
