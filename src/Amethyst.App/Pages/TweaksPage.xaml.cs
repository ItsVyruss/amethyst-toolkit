using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// Tweak manager for one or more definition files: Windows Optimization (every Windows category and maintenance
/// action, grouped) and each app module. Search, status filters and a category picker narrow the list; the
/// switches stage changes that are applied together, so several changes share one administrator prompt and one
/// restore point. Every status comes from reading the PC (TweakEngine.Evaluate), never from what was clicked.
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
    private string _filter = "all";
    private string? _category;
    private string[] _words = [];
    private string? _showId;
    private bool _loaded;

    private static readonly (string Key, string Label)[] FilterNames =
    [
        ("all", "All"), ("applied", "Applied"), ("notApplied", "Not applied"), ("recommended", "Recommended"),
        ("attention", "Needs attention"), ("restart", "Restart required"), ("unsupported", "Unsupported"),
    ];

    /// <summary>An app module page (one definition file).</summary>
    public TweaksPage(MainWindow main, TweakCategory category) : this(main, category.Title, category.Description, [category]) { }

    public TweaksPage(MainWindow main, string title, string description, IReadOnlyList<TweakCategory> categories)
    {
        InitializeComponent();
        _main = main;
        _categories = categories;
        _area = title;
        TitleText.Text = title;
        DescriptionText.Text = description;
        _items = categories.SelectMany(c => c.Tweaks).Select(t => new TweakItem(t)).ToList();
        foreach (var i in _items) i.PendingChanged += UpdatePendingBar;

        _view = new ListCollectionView(_items) { Filter = o => o is TweakItem i && Matches(i) };
        List.ItemsSource = _view;

        foreach (var (key, label) in FilterNames)
        {
            var chip = new RadioButton { Style = (Style)FindResource("FilterChip"), GroupName = "filter_" + GetHashCode(), IsChecked = key == "all", Tag = key, Content = label };
            System.Windows.Automation.AutomationProperties.SetName(chip, label);
            chip.Checked += (_, _) => { _filter = key; ApplyFilter(); };
            _chips[key] = chip;
            Filters.Children.Add(chip);
        }

        if (categories.Count > 1)
        {
            CategoryBox.Visibility = Visibility.Visible;
            CategoryBox.ItemsSource = new[] { "All categories" }.Concat(categories.Select(c => c.Title)).ToList();
            CategoryBox.SelectedIndex = 0;
        }

        var isActions = _items.All(i => i.IsAction);
        RecommendedButton.Visibility = isActions || !_items.Any(i => i.IsRecommended) ? Visibility.Collapsed : Visibility.Visible;
        ExplorerButton.Visibility = _items.Any(i => i.Tweak.Restart == RestartRequirement.Explorer) ? Visibility.Visible : Visibility.Collapsed;
        if (categories.Count == 1 && categories[0].Id == "network") ExtraSection.Content = new DnsSection(main);
        if (categories.Count == 1 && categories[0].App != null) BuildAppBanner(categories[0].App!);
        ApplyFilter();
        Loaded += async (_, _) =>
        {
            if (_loaded) return;
            _loaded = true;
            await RefreshAsync();
            if (_showId != null) ScrollTo(_showId);
        };
    }

    // ---------- Filtering ----------

    private bool Matches(TweakItem i)
    {
        if (_category != null && i.CategoryId != _category) return false;
        // Retired tweaks only appear while they are still applied on this PC, so they can be undone.
        if (i.IsRetired && !i.ShowRetired) return false;
        var s = i.State.Status;
        var ok = _filter switch
        {
            "applied" => i.IsToggle && s == TweakStatus.Applied,
            "notApplied" => i.IsToggle && s is TweakStatus.NotApplied or TweakStatus.Partial,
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
        EmptyText.Visibility = shown == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = _words.Length > 0 ? "Nothing on this page matches your search and filter." : "Nothing here matches this filter.";
        List.BorderThickness = new Thickness(0, shown > 0 && _view.GroupDescriptions.Count == 0 ? 1 : 0, 0, 0);
        // DNS servers live with the Network category.
        if (_categories.Count > 1)
        {
            var network = _category == "network";
            if (network && ExtraSection.Content == null) ExtraSection.Content = new DnsSection(_main);
            else if (!network) ExtraSection.Content = null;
        }
    }

    private void UpdateCounts()
    {
        foreach (var (key, label) in FilterNames)
        {
            var saved = _filter;
            _filter = key;
            var n = _items.Count(i => (_category == null || i.CategoryId == _category) && Matches(i));
            _filter = saved;
            _chips[key].Content = n > 0 || key == "all" ? $"{label}  {n}" : label;
        }
    }

    private void Search_Changed(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _words = SearchBox.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        ApplyFilter();
        UpdateCounts();
    }

    private void Category_Changed(object sender, SelectionChangedEventArgs e)
    {
        var index = CategoryBox.SelectedIndex;
        _category = index <= 0 ? null : _categories[index - 1].Id;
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
            var cat = id["category:".Length..];
            var index = _categories.ToList().FindIndex(c => c.Id == cat);
            if (index >= 0 && _categories.Count > 1) CategoryBox.SelectedIndex = index + 1;
            return;
        }
        var item = _items.FirstOrDefault(i => i.Tweak.Id == id);
        if (item == null) return;
        SearchBox.Text = "";
        _chips["all"].IsChecked = true;
        // Show just its category: the user sees the tweak among its neighbours, and the list isn't grouped.
        if (_categories.Count > 1) CategoryBox.SelectedIndex = _categories.ToList().FindIndex(c => c.Id == item.CategoryId) + 1;
        foreach (var i in _items) i.Highlighted = false;
        item.Expanded = true;
        item.Highlighted = true;
        _showId = id;
        if (_loaded) ScrollTo(id);
    }

    /// <summary>Opens the page on one status filter (e.g. "recommended" from the dashboard).</summary>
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
            var b = new Button { Content = "Preset: " + preset.Name, Style = (Style)FindResource("Secondary"), Margin = new Thickness(0, 0, 8, 0), ToolTip = preset.Description };
            var p = preset;
            b.Click += (_, _) =>
            {
                // A preset only switches things on; anything else you set stays as it is.
                foreach (var i in _items.Where(i => i.CanToggle && p.Tweaks.Contains(i.Tweak.Id))) i.Desired = true;
            };
            PresetPanel.Children.Add(b);
        }
        var clear = new Button { Content = "Restore all defaults", Style = (Style)FindResource("Ghost"), ToolTip = "Undo every change on this page" };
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
        ApplyFilter();
        UpdateCounts();
        UpdatePendingBar();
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
        PendingText.Text = string.Join(", ", new[] { apply > 0 ? $"{apply} to apply" : null, undo > 0 ? $"{undo} to revert" : null }.Where(s => s != null));
        PendingHint.Text = pending.Any(i => i.NeedsAdmin) ? "Windows will ask for administrator permission." : "No administrator rights needed.";
    }

    private void Recommended_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items.Where(i => i.CanToggle && i.IsRecommended && Matches(i))) i.Desired = true;
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Desired = i.IsApplied;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        if (pending.Count == 0) return;
        var toApply = pending.Where(i => i.Desired && !i.IsRetired).Select(i => i.Tweak).ToList();
        var toUndo = pending.Where(i => !i.Desired).Select(i => i.Tweak).ToList();

        var notes = new List<string>();
        foreach (var t in toApply.Where(t => t.Risk != Risk.Safe)) notes.Add($"{t.Risk}: {t.Name}. {t.Impact}");
        var applyingIds = toApply.Select(t => t.Id).ToHashSet();
        var appliedIds = _items.Where(i => i.IsApplied).Select(i => i.Tweak.Id).Concat(applyingIds).ToHashSet();
        foreach (var t in toApply)
            foreach (var c in t.Conflicts.Where(appliedIds.Contains))
                notes.Add($"Conflict: {t.Name} conflicts with {DefinitionCatalog.Default.Find(c)?.Name ?? c}.");
        var risky = toApply.Any(t => t.Risk != Risk.Safe) || pending.Any(i => i.NeedsAdmin);
        if (risky && Amethyst.Core.AppSettings.Current.CreateRestorePoints) notes.Add("You'll be asked whether to create a System Restore point first.");
        notes.Add("Original values are backed up so each change can be undone here.");

        var summary = string.Join("\n", toApply.Select(t => "Apply: " + t.Name).Concat(toUndo.Select(t => "Undo: " + t.Name)));
        if (!Dialog.Confirm(_main, $"Apply {pending.Count} change{(pending.Count == 1 ? "" : "s")}?", summary, "Apply", DialogKind.Question, notes)) return;

        await RunJob(new TweakJob { Title = $"{_area}: {pending.Count} change(s)", Apply = toApply.Select(t => t.Id).ToList(), Undo = toUndo.Select(t => t.Id).ToList() },
            pending.Any(i => i.NeedsAdmin), risky, Jobs.RestartNote(toApply.Concat(toUndo)));
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.Tag is not TweakItem item) return;
        var t = item.Tweak;
        var message = t.Confirm ?? $"{t.Description}\n\n{t.Impact}";
        if (!Dialog.Confirm(_main, t.Name, message, "Run", t.Risk == Risk.Safe ? DialogKind.Question : DialogKind.Warning, [t.Steps.Select(s => s.Describe()).Aggregate((a, b) => a + "\n" + b)])) return;
        await RunJob(new ActionJob { Title = t.Name, TweakId = t.Id }, t.RequiresAdmin, false, null);
    }

    private async Task RunJob(OperationJob job, bool needsAdmin, bool restorePoint, string? note)
    {
        SetBusy(true);
        try
        {
            var result = await Jobs.RunAsync(_main, job, needsAdmin, restorePoint);
            if (result == null) return;
            var outcome = result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed;
            OperationHistory.Add(_area, job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
            Jobs.ShowResults(_main, job.Title, result, string.IsNullOrEmpty(note) ? null : note);
        }
        finally
        {
            await RefreshAsync();
            SetBusy(false);
        }
    }

    private void SetBusy(bool busy)
    {
        Busy.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        List.IsEnabled = !busy;
        ApplyButton.IsEnabled = DiscardButton.IsEnabled = !busy;
    }

    private async void RestartExplorer_Click(object sender, RoutedEventArgs e)
    {
        if (!Dialog.Confirm(_main, "Restart Explorer?", "The taskbar and open File Explorer windows will close and reopen. Unsaved work in other apps is not affected.", "Restart")) return;
        var r = await Elevated.RunAsync(new CommandJob { Title = "Restart Explorer", Kind = "restartExplorer" }, needsAdmin: false);
        if (!r.AllSucceeded) Jobs.ShowResults(_main, "Restart Explorer", r);
    }
}
