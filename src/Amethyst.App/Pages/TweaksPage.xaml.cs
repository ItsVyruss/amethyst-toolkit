using System.IO;
using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>Generic page for any definition file: Windows categories, maintenance actions and app modules.</summary>
public partial class TweaksPage : UserControl
{
    private readonly MainWindow _main;
    private readonly TweakCategory _category;
    private readonly List<TweakItem> _items;
    private readonly TweakEngine _engine = new();

    public TweaksPage(MainWindow main, TweakCategory category)
    {
        InitializeComponent();
        _main = main;
        _category = category;
        TitleText.Text = category.Title;
        DescriptionText.Text = category.Description;
        _items = category.Tweaks.Select(t => new TweakItem(t)).ToList();
        foreach (var i in _items) i.PendingChanged += UpdatePendingBar;
        List.ItemsSource = _items;

        var isActions = _items.All(i => i.IsAction);
        RecommendedButton.Visibility = isActions || !_items.Any(i => i.IsRecommended) ? Visibility.Collapsed : Visibility.Visible;
        ExplorerButton.Visibility = _items.Any(i => i.Tweak.Restart == RestartRequirement.Explorer) ? Visibility.Visible : Visibility.Collapsed;
        if (category.Id == "network") ExtraSection.Content = new DnsSection(main);
        if (category.App != null) BuildAppBanner(category.App);
        Loaded += async (_, _) => await RefreshAsync();
    }

    private void BuildAppBanner(AppModule app)
    {
        AppBanner.Visibility = Visibility.Visible;
        var installed = app.DetectPaths.Select(Environment.ExpandEnvironmentVariables).FirstOrDefault(File.Exists);
        AppDot.Fill = installed != null ? Brushes2.Ok : Brushes2.Muted;
        AppStatus.Text = installed != null ? $"{app.Name} is installed" : $"{app.Name} was not found on this PC. Settings can still be set and apply once it is installed.";
        AppNote.Text = string.Join(" ", new[] { app.RestartHint, app.PolicyNote }.Where(s => !string.IsNullOrWhiteSpace(s)));
        foreach (var preset in _category.Presets)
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

    public async Task RefreshAsync()
    {
        var states = await Task.Run(() => _items.Select(i => _engine.Evaluate(i.Tweak)).ToList());
        for (var n = 0; n < _items.Count; n++) _items[n].State = states[n];
        UpdatePendingBar();
    }

    private void UpdatePendingBar()
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        PendingBar.Visibility = pending.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (pending.Count == 0) return;
        var apply = pending.Count(i => i.Desired);
        var undo = pending.Count - apply;
        PendingText.Text = string.Join(", ", new[] { apply > 0 ? $"{apply} to apply" : null, undo > 0 ? $"{undo} to undo" : null }.Where(s => s != null));
        PendingHint.Text = pending.Any(i => i.NeedsAdmin) ? "Windows will ask for administrator permission." : "No administrator rights needed.";
    }

    private void Recommended_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items.Where(i => i.CanToggle && i.IsRecommended)) i.Desired = true;
    }

    private void Discard_Click(object sender, RoutedEventArgs e)
    {
        foreach (var i in _items) i.Desired = i.IsApplied;
    }

    private async void Apply_Click(object sender, RoutedEventArgs e)
    {
        var pending = _items.Where(i => i.IsPending).ToList();
        if (pending.Count == 0) return;
        var toApply = pending.Where(i => i.Desired).Select(i => i.Tweak).ToList();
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

        await RunJob(new TweakJob { Title = $"{_category.Title}: {pending.Count} change(s)", Apply = toApply.Select(t => t.Id).ToList(), Undo = toUndo.Select(t => t.Id).ToList() },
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
            OperationHistory.Add(_category.Title, job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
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
