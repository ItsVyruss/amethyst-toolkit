using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Elevation;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// What's applied on this PC and what's still recommended. Every count comes from reading the PC: tweaks through
/// TweakEngine.Evaluate, playbooks through PlaybookExecutor.StatusAsync (registry, services; scheduled tasks are
/// left Unknown here because reading them starts a process). Nothing is assumed from what was clicked.
/// </summary>
public sealed class DashboardPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private int _generation;

    private const int RecommendedShown = 8;

    private sealed record Area(string Title, string? CategoryId, string Page, List<(Tweak Tweak, TweakState State)> Rows);

    public DashboardPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Dashboard", "");
        _body = body;
        actions.Children.Add(Layout.Button("Refresh", "Secondary", (_, _) => Refresh(), "Read the PC again"));
        Content = root;
        _body.Children.Add(Layout.Muted("Reading this PC…"));
        Loaded += (_, _) => Refresh();
    }

    public async void Refresh()
    {
        var generation = ++_generation;
        var data = await Task.Run(() =>
        {
            var engine = new TweakEngine();
            var catalog = DefinitionCatalog.Default;
            var areas = new List<Area>();
            foreach (var cat in catalog.ByGroup("windows").Concat(catalog.ByGroup("app")))
            {
                if (cat.App != null && !cat.App.DetectPaths.Select(Environment.ExpandEnvironmentVariables).Any(File.Exists)) continue; // app not installed
                var rows = cat.Tweaks.Where(t => t.Kind == TweakKind.Toggle).Select(t => (t, engine.Evaluate(t))).ToList();
                if (rows.Count > 0) areas.Add(new Area(cat.Title, cat.Id, cat.Group == "app" ? cat.Id : "optimization", rows));
            }
            return (Areas: areas, Info: SystemInfoService.Collect(), Plan: PowerService.ActivePlan(),
                Playbooks: PlaybookLibrary.All(), Recent: OperationHistory.Recent(6));
        });
        if (generation != _generation) return;
        Render(data.Areas, data.Info, data.Plan, data.Playbooks, data.Recent);
        await FillPlaybooksAsync(data.Playbooks, generation);
    }

    // ---------- Layout ----------

    private StackPanel _playbookRows = new();

    private void Render(List<Area> areas, SystemSummary info, PowerPlan? plan, List<PlaybookEntry> playbooks, IReadOnlyList<OperationRecord> recent)
    {
        _body.Children.Clear();
        var all = areas.SelectMany(a => a.Rows).ToList();
        var applied = all.Count(r => r.State.Status == TweakStatus.Applied);
        var total = all.Count(r => r.State.Status != TweakStatus.Unavailable);
        var todo = all.Where(r => r.Tweak.Recommended == true && r.State.Status is TweakStatus.NotApplied or TweakStatus.Partial).ToList();
        var attention = all.Count(r => r.State.Status is TweakStatus.Partial or TweakStatus.Error);
        _main.SetStatus((applied, total, todo.Count));

        // Summary line: plain text, not big numbers.
        var summary = new TextBlock { Foreground = Brushes2.Get("Text"), FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        summary.Inlines.Add(new System.Windows.Documents.Run($"{applied} of {total}") { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        summary.Inlines.Add(new System.Windows.Documents.Run(" tweaks applied"));
        summary.Inlines.Add(new System.Windows.Documents.Run(todo.Count == 0 ? "  ·  every recommended tweak is applied" : $"  ·  {todo.Count} recommended not applied yet")
            { Foreground = todo.Count == 0 ? Brushes2.Ok : Brushes2.Accent });
        if (attention > 0) summary.Inlines.Add(new System.Windows.Documents.Run($"  ·  {attention} need attention") { Foreground = Brushes2.Warn });
        _body.Children.Add(summary);

        var grid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(3, GridUnitType.Star), MinWidth = 380 });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star), MinWidth = 260 });

        // Optimization by area
        var left = new StackPanel();
        left.Children.Add(Layout.Section("Optimization", 12));
        var table = new StackPanel();
        foreach (var a in areas)
        {
            var ok = a.Rows.Count(r => r.State.Status == TweakStatus.Applied);
            var n = a.Rows.Count(r => r.State.Status != TweakStatus.Unavailable);
            var rec = a.Rows.Count(r => r.Tweak.Recommended == true && r.State.Status is TweakStatus.NotApplied or TweakStatus.Partial);
            var att = a.Rows.Count(r => r.State.Status is TweakStatus.Partial or TweakStatus.Error);
            var note = rec > 0 ? ($"{rec} recommended", Brushes2.Accent) : att > 0 ? ($"{att} need attention", Brushes2.Warn) : ("Done", Brushes2.Ok);
            var page = a.Page;
            var category = a.CategoryId;
            table.Children.Add(AreaRow(a.Title, ok, n, $"{ok} / {n}", note.Item1, note.Item2, () =>
            {
                _main.Navigate(page);
                if (page == "optimization" && category != null) (_main.PageHost.Content as TweaksPage)?.ShowTweak("category:" + category);
            }));
        }
        _playbookRows = new StackPanel();
        foreach (var p in playbooks)
            _playbookRows.Children.Add(AreaRow(p.Title, 0, 0, "", "Checking…", Brushes2.Muted, () => OpenPlaybook(p.Id)));
        if (playbooks.Count == 0)
            _playbookRows.Children.Add(AreaRow("Playbook", 0, 0, "", "None imported", Brushes2.Muted, () => _main.Navigate("playbooks")));
        table.Children.Add(_playbookRows);
        left.Children.Add(Layout.Panel(table));
        grid.Children.Add(left);

        // System overview
        var right = new StackPanel();
        right.Children.Add(Layout.Section("This PC", 12));
        var sys = new StackPanel();
        var gpu = info.Gpus.FirstOrDefault(g => g.NvidiaVersion != null) ?? info.Gpus.FirstOrDefault();
        sys.Children.Add(Spec("Processor", $"{info.Cpu}\n{info.Cores} cores, {info.Threads} threads"));
        sys.Children.Add(Spec("Graphics", gpu == null ? "Not detected" : gpu.Name + (gpu.NvidiaVersion != null ? $"\nDriver {gpu.NvidiaVersion}" : "")));
        sys.Children.Add(Spec("Memory", Maintenance.FormatBytes(info.MemoryBytes)));
        sys.Children.Add(Spec("Windows", info.Windows));
        sys.Children.Add(Spec("Motherboard", Nonempty(info.Motherboard)));
        sys.Children.Add(Spec("BIOS", Nonempty(info.Bios)));
        sys.Children.Add(Spec("Power plan", plan?.Name ?? "Unknown"));
        var update = _main.AvailableUpdate;
        sys.Children.Add(Spec("Amethyst", $"{AppInfo.Version}{(AppPaths.IsPortable ? " portable" : "")}" +
            (update != null ? $"\n{update.Version} available" : AppSettings.Current.LastUpdateError != null ? "\nUpdate check failed" : AppSettings.Current.LastUpdateCheck != null ? "\nUp to date" : ""),
            update != null ? Brushes2.Accent : null, last: true));
        right.Children.Add(Layout.Panel(sys));
        Grid.SetColumn(right, 2);
        grid.Children.Add(right);
        _body.Children.Add(grid);

        // Recommended for your system
        var head = new DockPanel { Margin = new Thickness(0, 22, 0, 8) };
        if (todo.Count > RecommendedShown)
        {
            var more = new Button { Style = (Style)FindResource("Link"), Content = $"Show all {todo.Count}", VerticalAlignment = VerticalAlignment.Bottom };
            more.Click += (_, _) => { _main.Navigate("optimization"); (_main.PageHost.Content as TweaksPage)?.ShowFilter("recommended"); };
            DockPanel.SetDock(more, Dock.Right);
            head.Children.Add(more);
        }
        head.Children.Add(new TextBlock { Text = "Recommended for your system", Style = (Style)FindResource("SectionTitle") });
        _body.Children.Add(head);
        if (todo.Count == 0)
            _body.Children.Add(Layout.Muted("Every recommended tweak is applied. Nothing left to do here."));
        else
        {
            var list = new StackPanel();
            var shown = todo.Take(RecommendedShown).ToList();
            for (var i = 0; i < shown.Count; i++) list.Children.Add(RecommendationRow(shown[i].Tweak, shown[i].State, i == shown.Count - 1));
            _body.Children.Add(Layout.Panel(list));
        }

        // Recent activity
        var actHead = new DockPanel { Margin = new Thickness(0, 22, 0, 8) };
        var history = new Button { Style = (Style)FindResource("Link"), Content = "View history", VerticalAlignment = VerticalAlignment.Bottom };
        history.Click += (_, _) => _main.Navigate("history");
        DockPanel.SetDock(history, Dock.Right);
        actHead.Children.Add(history);
        actHead.Children.Add(new TextBlock { Text = "Recent activity", Style = (Style)FindResource("SectionTitle") });
        _body.Children.Add(actHead);
        _body.Children.Add(recent.Count == 0 ? Layout.Muted("Nothing has been changed yet.") : Layout.Panel(HistoryPage.Rows(recent)));
        Motion.Reveal(_body, 120);
    }

    /// <summary>One area: name, a thin progress bar, the count and what's left. The whole row opens the area.</summary>
    private Button AreaRow(string title, int done, int total, string count, string note, Brush noteBrush, Action open)
    {
        var g = new Grid { Margin = new Thickness(14, 8, 12, 8) };
        // The name gets a fixed column so it never truncates first; the bar takes whatever is left.
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 40 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) });
        g.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = title });
        var bar = new ProgressBar { Maximum = Math.Max(total, 1), Value = 0, Height = 3, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0), Visibility = total > 0 ? Visibility.Visible : Visibility.Hidden };
        Motion.SetProgress(bar, done);
        Grid.SetColumn(bar, 1); g.Children.Add(bar);
        var c = new TextBlock { Text = count, Foreground = Brushes2.Get("Text"), FontSize = 12, VerticalAlignment = VerticalAlignment.Center, FontFamily = (FontFamily)FindResource("Font.Mono"), HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(c, 2); g.Children.Add(c);
        var n = new TextBlock { Text = note, Foreground = noteBrush, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(n, 3); g.Children.Add(n);
        var b = new Button { Style = (Style)FindResource("RowButton"), Content = g, ToolTip = "Open" };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => open();
        return b;
    }

    private static Border Spec(string label, string value, Brush? brush = null, bool last = false)
    {
        var g = new Grid { Margin = new Thickness(14, 7, 14, 7) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12 });
        var v = new TextBlock { Text = value, Foreground = brush ?? Brushes2.Get("Text.Strong"), FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1); g.Children.Add(v);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private Border RecommendationRow(Tweak t, TweakState state, bool last)
    {
        var g = new Grid { Margin = new Thickness(14, 10, 12, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var name = new TextBlock { Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap };
        name.Inlines.Add(new System.Windows.Documents.Run(t.Name) { FontWeight = FontWeights.SemiBold });
        name.Inlines.Add(new System.Windows.Documents.Run("   " + (t.Category?.Title ?? "")) { Foreground = Brushes2.Muted, FontSize = 11.5 });
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = t.Description, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        if (!string.IsNullOrWhiteSpace(t.Impact))
            text.Children.Add(new TextBlock { Text = "Benefit: " + t.Impact, Foreground = Brushes2.Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        right.Children.Add(new TextBlock
        {
            Text = state.Status == TweakStatus.Partial ? "Partly applied" : "Not applied", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0),
            Foreground = state.Status == TweakStatus.Partial ? Brushes2.Warn : Brushes2.Muted,
        });
        var details = Layout.Button("Details", "Ghost", (_, _) =>
        {
            var page = t.Category?.Group == "app" ? t.Category.Id : "optimization";
            _main.Navigate(page);
            (_main.PageHost.Content as TweaksPage)?.ShowTweak(t.Id);
        });
        right.Children.Add(details);
        var apply = Layout.Button("Apply", "Primary", async (s, _) =>
        {
            ((Button)s).IsEnabled = false;
            await ApplyAsync(t);
        });
        apply.Padding = new Thickness(14, 4, 14, 4);
        right.Children.Add(apply);
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    /// <summary>Applies one tweak the same way its page does: confirm, back up, elevate if needed, read back.</summary>
    private async Task ApplyAsync(Tweak t)
    {
        var notes = new List<string>();
        if (t.Risk != Risk.Safe) notes.Add($"{t.Risk}: {t.Impact}");
        var risky = t.Risk != Risk.Safe || t.RequiresAdmin;
        if (risky && AppSettings.Current.CreateRestorePoints) notes.Add("You'll be asked whether to create a System Restore point first.");
        notes.Add("The original values are backed up, so you can undo this on its page.");
        if (!Dialog.Confirm(_main, $"Apply \"{t.Name}\"?", t.Description, "Apply", DialogKind.Question, notes)) { Refresh(); return; }
        var job = new TweakJob { Title = $"{t.Category?.Title}: {t.Name}", Apply = [t.Id], Undo = [] };
        var result = await Jobs.RunAsync(_main, job, t.RequiresAdmin, risky);
        if (result != null)
        {
            var outcome = result.AllSucceeded ? OperationOutcome.Success : result.Results.Any(r => r.Success) ? OperationOutcome.Partial : OperationOutcome.Failed;
            OperationHistory.Add("Dashboard", job.Title, outcome, string.Join("; ", result.Results.Where(r => !r.Success).Select(r => $"{r.Name}: {r.Message}")));
            Jobs.ShowResults(_main, job.Title, result, Jobs.RestartNote([t]));
        }
        Refresh();
    }

    // ---------- Playbooks ----------

    private async Task FillPlaybooksAsync(List<PlaybookEntry> playbooks, int generation)
    {
        for (var i = 0; i < playbooks.Count; i++)
        {
            var p = playbooks[i];
            Button row;
            try
            {
                var report = await Task.Run(() => new PlaybookExecutor().StatusAsync(p, includeTasks: false));
                if (generation != _generation) return;
                var unknown = report.Count(ItemStatus.Unknown);
                var attention = report.Count(ItemStatus.NeedsAttention);
                var restart = report.Count(ItemStatus.RestartRequired);
                var (note, brush) = attention > 0 ? ($"{attention} need attention", Brushes2.Warn)
                    : restart > 0 ? ("Restart to finish", Brushes2.Accent)
                    : unknown > 0 ? ($"{unknown} unverified", Brushes2.Muted)
                    : ("Done", Brushes2.Ok);
                row = AreaRow(p.Title, report.InPlace, report.Applicable, $"{report.InPlace} / {report.Applicable}", note, brush, () => OpenPlaybook(p.Id));
                row.ToolTip = $"{report.InPlace} of {report.Applicable} actions that apply to this PC are in place (read from the registry and services). " +
                              $"{unknown} can't be verified here: commands, removals and scheduled tasks. Open the playbook and use Check status for a full check.";
            }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                row = AreaRow(p.Title, 0, 0, "", "Unknown", Brushes2.Warn, () => OpenPlaybook(p.Id));
                row.ToolTip = ex.Message;
                Log.Warn($"Dashboard: {p.Title}: {ex.Message}");
            }
            _playbookRows.Children[i] = row;
        }
    }

    private void OpenPlaybook(string id)
    {
        _main.Navigate("playbooks");
        (_main.PageHost.Content as PlaybooksPage)?.Select(id);
    }

    private static string Nonempty(string s) => string.IsNullOrWhiteSpace(s) ? "Unknown" : s;
}
