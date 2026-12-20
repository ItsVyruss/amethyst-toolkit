using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// The state of this PC at a glance, and what still needs doing. Every count comes from reading the PC: tweaks
/// through TweakEngine.Evaluate, playbooks through PlaybookExecutor.StatusAsync (registry, services; scheduled tasks
/// are left Unknown here because reading them starts a process). Nothing is assumed from what was clicked, and
/// nothing is re-read until the page is opened again or Refresh is used.
/// </summary>
public sealed class DashboardPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly TextBlock _subtitle;
    private int _generation;
    private List<(Tweak Tweak, TweakState State)> _rows = [];

    private const int RecommendedShown = 6;

    private sealed record Area(string Title, string? CategoryId, string Page, List<(Tweak Tweak, TweakState State)> Rows);

    public DashboardPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Dashboard", "Reading this PC…");
        _subtitle = (TextBlock)((StackPanel)((DockPanel)root.Children[0]).Children[1]).Children[1];
        _body = body;
        actions.Children.Add(Layout.Button("Refresh", "Secondary", (_, _) => Refresh(), "Read the PC again", ""));
        Content = root;
        _body.Children.Add(Skeleton());
        Loaded += (_, _) => Refresh();
    }

    /// <summary>Placeholder blocks in the final layout's shape while the first read runs (typically well under a second).</summary>
    private static UIElement Skeleton()
    {
        var sp = new StackPanel { Opacity = 0.6 };
        sp.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"], Height = 112 });
        var tiles = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 12, -6, 0) };
        for (var i = 0; i < 4; i++) tiles.Children.Add(new Border { Style = (Style)Application.Current.Resources["Panel"], Height = 92, Margin = new Thickness(6, 0, 6, 0) });
        sp.Children.Add(tiles);
        return sp;
    }

    public async void Refresh()
    {
        var generation = ++_generation;
        await BundledPlaybooks.Ready; // instant except on a fresh copy's first start
        var data = await Task.Run(() =>
        {
            var engine = new TweakEngine();
            var areas = new List<Area>();
            foreach (var cat in MainWindow.TweakCategories())
            {
                var rows = cat.Tweaks.Where(t => t.Kind == TweakKind.Toggle && !t.Retired).Select(t => (t, engine.Evaluate(t))).ToList();
                if (rows.Count > 0) areas.Add(new Area(cat.Title, cat.Id, cat.Group == "app" ? cat.Id : "optimization", rows));
            }
            var drive = Path.GetPathRoot(Environment.SystemDirectory) is { } r ? new DriveInfo(r) : null;
            (long Free, long Total)? disk = null;
            try { if (drive is { IsReady: true }) disk = (drive.AvailableFreeSpace, drive.TotalSize); } catch (IOException) { }
            return (Areas: areas, Info: SystemInfoService.Collect(), Plan: PowerService.ActivePlan(), Playbooks: PlaybookLibrary.All(),
                Recent: OperationHistory.Recent(5), Memory: Native.Memory(), Disk: disk, DriveName: drive?.Name);
        });
        if (generation != _generation) return;
        Render(data.Areas, data.Info, data.Plan, data.Playbooks, data.Recent, data.Memory, data.Disk, data.DriveName);
        await FillPlaybooksAsync(data.Playbooks, generation);
    }

    // ---------- Layout ----------

    private StackPanel _playbookRows = new();

    private void Render(List<Area> areas, SystemSummary info, PowerPlan? plan, List<PlaybookEntry> playbooks, IReadOnlyList<OperationRecord> recent,
        (ulong Used, ulong Total)? memory, (long Free, long Total)? disk, string? driveName)
    {
        _body.Children.Clear();
        _rows = areas.SelectMany(a => a.Rows).ToList();
        var (applied, total, todoCount, attention) = TweakRunner.Count(_rows);
        var todo = _rows.Where(r => TweakRunner.IsTodo(r.Tweak, r.State)).ToList();
        _main.SetStatus((applied, total, todoCount));
        _subtitle.Text = $"Read from this PC at {DateTime.Now:t}. Every status is checked against the registry, not remembered.";

        _body.Children.Add(StatusBanner(applied, total, todo));
        _body.Children.Add(Tiles(applied, total, todoCount, attention, playbooks));

        // Left: what to do, then progress by area. Right: this PC, resources, recent activity.
        var left = new StackPanel();
        var right = new StackPanel();

        var viewAll = new Button { Style = (Style)FindResource("Link"), Content = todo.Count > RecommendedShown ? $"View all {todo.Count}" : "Open Pending Changes" };
        viewAll.Click += (_, _) => _main.Navigate("pending");
        left.Children.Add(Layout.Section("Recommended changes", viewAll, 0));
        if (todo.Count == 0)
            left.Children.Add(Layout.Empty("Every recommended tweak is applied. Nothing left to do here.", ""));
        else
        {
            var list = new StackPanel();
            var shown = todo.Take(RecommendedShown).ToList();
            for (var i = 0; i < shown.Count; i++) list.Children.Add(RecommendationRow(shown[i].Tweak, shown[i].State, i == shown.Count - 1));
            left.Children.Add(Layout.Panel(list));
        }

        left.Children.Add(Layout.Section("Optimization by area"));
        var table = new StackPanel();
        foreach (var a in areas)
        {
            var ok = a.Rows.Count(r => r.State.Status == TweakStatus.Applied);
            var n = a.Rows.Count(r => r.State.Status != TweakStatus.Unavailable);
            var rec = a.Rows.Count(r => TweakRunner.IsTodo(r.Tweak, r.State));
            var att = a.Rows.Count(r => r.State.Status is TweakStatus.Partial or TweakStatus.Error);
            var note = rec > 0 ? ($"{rec} recommended", Tone.Accent) : att > 0 ? ($"{att} need attention", Tone.Warn) : ("Done", Tone.Ok);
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
            _playbookRows.Children.Add(AreaRow(p.Title, 0, 0, "", "Checking…", Tone.Neutral, () => OpenPlaybook(p.Id)));
        if (playbooks.Count == 0)
            _playbookRows.Children.Add(AreaRow("Debloat playbook", 0, 0, "", "None imported", Tone.Neutral, () => _main.Navigate("playbooks")));
        table.Children.Add(_playbookRows);
        left.Children.Add(Layout.Panel(table));

        var sys = new StackPanel();
        var gpu = info.Gpus.FirstOrDefault(g => g.NvidiaVersion != null) ?? info.Gpus.FirstOrDefault();
        sys.Children.Add(Spec("Processor", info.Cpu, $"{info.Cores} cores, {info.Threads} threads"));
        sys.Children.Add(Spec("Graphics", gpu == null ? "Not detected" : gpu.Name, gpu?.NvidiaVersion != null ? $"Driver {gpu.NvidiaVersion}" : gpu != null ? $"Driver {gpu.DriverVersion}" : null));
        sys.Children.Add(Spec("Windows", info.Windows, info.Edition));
        sys.Children.Add(Spec("Motherboard", Nonempty(info.Motherboard), Nonempty(info.Bios) is var bios && bios != "Unknown" ? "BIOS " + bios : null));
        sys.Children.Add(Spec("Power plan", plan?.Name ?? "Unknown", null, last: true));
        var details = new Button { Style = (Style)FindResource("Link"), Content = "System information" };
        details.Click += (_, _) => _main.Navigate("sysinfo");
        right.Children.Add(Layout.Section("This PC", details, 0));
        right.Children.Add(Layout.Panel(sys));

        right.Children.Add(Layout.Section("Resources"));
        var res = new StackPanel { Margin = new Thickness(16, 14, 16, 14) };
        if (memory is { } m)
            res.Children.Add(Meter("Memory in use", $"{Maintenance.FormatBytes((long)m.Used)} of {Maintenance.FormatBytes((long)m.Total)}", (double)m.Used / m.Total));
        else
            res.Children.Add(Meter("Memory", Maintenance.FormatBytes(info.MemoryBytes), null));
        if (disk is { } d)
            res.Children.Add(Meter($"System drive {driveName?.TrimEnd('\\')}", $"{Maintenance.FormatBytes(d.Free)} free of {Maintenance.FormatBytes(d.Total)}", 1 - (double)d.Free / d.Total, top: 14));
        var up = new TextBlock { Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 14, 0, 0) };
        up.Inlines.Add(new Run("Uptime  "));
        up.Inlines.Add(new Run($"{(int)info.Uptime.TotalDays}d {info.Uptime.Hours}h {info.Uptime.Minutes}m") { Foreground = Brushes2.Get("Text") });
        up.Inlines.Add(new Run("   ·   Read when this page opened"));
        res.Children.Add(up);
        right.Children.Add(Layout.Panel(res));

        var history = new Button { Style = (Style)FindResource("Link"), Content = "History & Rollback" };
        history.Click += (_, _) => _main.Navigate("history");
        right.Children.Add(Layout.Section("Recent activity", history));
        right.Children.Add(recent.Count == 0 ? Layout.Empty("Nothing has been changed yet.", "") : Layout.Panel(RecentRows(recent)));

        var columns = Layout.Columns(left, right, 3, 2, 960);
        columns.Margin = new Thickness(0, Layout.SectionGap, 0, 0);
        _body.Children.Add(columns);
        Motion.Reveal(_body, 120);
    }

    /// <summary>The headline: how many recommended changes remain, with the two ways to act on them.</summary>
    private Border StatusBanner(int applied, int total, List<(Tweak Tweak, TweakState State)> todo)
    {
        var done = todo.Count == 0;
        var d = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        if (done)
        {
            actions.Children.Add(Layout.Button("View applied tweaks", "Secondary", (_, _) => _main.Navigate("applied")));
            actions.Children.Add(Layout.Button("Browse all tweaks", "Secondary", (_, _) => _main.Navigate("optimization")));
        }
        else
        {
            actions.Children.Add(Layout.Button("Review changes", "Secondary", (_, _) => _main.Navigate("pending"), "Open Pending Changes to pick which ones to apply"));
            var all = Layout.Button($"Apply all {todo.Count}", "Primary", async (s, _) =>
            {
                ((Button)s).IsEnabled = false;
                await TweakRunner.RunAsync(_main, "Dashboard", todo.Select(r => r.Tweak).ToList(), [],
                    _rows.Where(r => r.State.Status == TweakStatus.Applied).Select(r => r.Tweak.Id));
                Refresh();
            }, "Apply every recommended change in one go. You'll see the full list and confirm first.", "");
            actions.Children.Add(all);
        }
        d.Children.Add(actions);

        var icon = new Border
        {
            Width = 40, Height = 40, CornerRadius = new CornerRadius(20), Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center,
            Background = Layout.ToneBackground(done ? Tone.Ok : Tone.Accent),
            Child = new TextBlock { Text = done ? "" : "", Style = (Style)FindResource("Icon"), FontSize = 18, HorizontalAlignment = HorizontalAlignment.Center, Foreground = Layout.ToneBrush(done ? Tone.Ok : Tone.Accent) },
        };
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock
        {
            Text = done ? "Your system is fully optimized." : $"Your system has {todo.Count} recommended change{(todo.Count == 1 ? "" : "s")} remaining.",
            FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 17, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap,
        });
        var areas = todo.GroupBy(r => r.Tweak.Category?.Title ?? "").Select(g => $"{g.Key} {g.Count()}").ToList();
        text.Children.Add(new TextBlock
        {
            Text = done ? $"{applied} of {total} tweaks are applied, including every recommended one. New recommendations appear here after an update."
                        : string.Join("  ·  ", areas.Take(5)) + (areas.Count > 5 ? "  ·  …" : ""),
            Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 4, 0, 0), TextWrapping = TextWrapping.Wrap,
        });
        var bar = new ProgressBar { Maximum = Math.Max(total, 1), Height = 4, Foreground = done ? Brushes2.Ok : Brushes2.Get("Accent"), ToolTip = $"{applied} of {total} tweaks applied" };
        Motion.SetProgress(bar, applied);
        // A star column capped at 520 px keeps the bar left-aligned under the text at any width.
        var barHost = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        barHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MaxWidth = 520 });
        barHost.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.0001, GridUnitType.Star) });
        barHost.Children.Add(bar);
        text.Children.Add(barHost);
        d.Children.Add(text);
        return new Border { Style = (Style)FindResource("Panel"), Padding = new Thickness(20, 18, 20, 18), Child = d };
    }

    /// <summary>Four counts that each open the list behind them. No vanity numbers.</summary>
    private UIElement Tiles(int applied, int total, int todo, int attention, List<PlaybookEntry> playbooks)
    {
        var update = _main.AvailableUpdate;
        var playbookUpdates = playbooks.Count(p => p.Update != null);
        var grid = new UniformGrid { Columns = 4, Margin = new Thickness(-6, 12, -6, 0) };
        grid.SizeChanged += (_, e) => grid.Columns = e.NewSize.Width < 760 ? 2 : 4;
        grid.Children.Add(Tile("Applied", $"{applied}", $"of {total}", "tweaks in place on this PC", Tone.Ok, () => _main.Navigate("applied")));
        grid.Children.Add(Tile("Pending", $"{todo}", null, todo == 0 ? "nothing recommended left" : "recommended, not applied yet", todo == 0 ? Tone.Ok : Tone.Accent, () => _main.Navigate("pending")));
        grid.Children.Add(Tile("Needs attention", $"{attention}", null, attention == 0 ? "no partial or unreadable tweaks" : "partly applied or unreadable", attention == 0 ? Tone.Neutral : Tone.Warn, () =>
        {
            _main.Navigate("optimization");
            (_main.PageHost.Content as TweaksPage)?.ShowFilter("attention");
        }));
        var updateText = update != null ? $"{update.Version}" : AppSettings.Current.LastUpdateError != null ? "Check failed" : AppSettings.Current.LastUpdateCheck != null ? "Up to date" : "Not checked";
        var updateSub = update != null ? "Amethyst update available" : $"Amethyst {AppInfo.Version}" + (playbookUpdates > 0 ? $"  ·  {playbookUpdates} playbook update{(playbookUpdates == 1 ? "" : "s")}" : "");
        grid.Children.Add(Tile("Updates", updateText, null, updateSub, update != null || playbookUpdates > 0 ? Tone.Accent : AppSettings.Current.LastUpdateError != null ? Tone.Warn : Tone.Neutral,
            () => _main.Navigate(update == null && playbookUpdates > 0 ? "playbooks" : "updates")));
        return grid;
    }

    private Button Tile(string label, string value, string? suffix, string caption, Tone tone, Action open)
    {
        var sp = new StackPanel();
        var head = new DockPanel();
        var dot = new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = Layout.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(dot, Dock.Right);
        head.Children.Add(dot);
        head.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12.5 });
        sp.Children.Add(head);
        var v = new TextBlock { Margin = new Thickness(0, 6, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis };
        v.Inlines.Add(new Run(value) { FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 22, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get("Text.Strong") });
        if (suffix != null) v.Inlines.Add(new Run(" " + suffix) { FontSize = 13, Foreground = Brushes2.Muted });
        sp.Children.Add(v);
        sp.Children.Add(new TextBlock { Text = caption, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = caption });
        var b = new Button { Style = (Style)FindResource("TileButton"), Content = sp, Margin = new Thickness(6, 0, 6, 0), ToolTip = $"Open {label.ToLowerInvariant()}" };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{label}: {value} {suffix} {caption}");
        b.Click += (_, _) => open();
        return b;
    }

    /// <summary>One area: name, a thin progress bar, the count and what's left. The whole row opens the area.</summary>
    private Button AreaRow(string title, int done, int total, string count, string note, Tone tone, Action open)
    {
        var g = new Grid { Margin = new Thickness(16, 11, 12, 11) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
        g.ColumnDefinitions.Add(new ColumnDefinition { MinWidth = 40 });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = title });
        var bar = new ProgressBar { Maximum = Math.Max(total, 1), Value = 0, Height = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0), Visibility = total > 0 ? Visibility.Visible : Visibility.Hidden,
            Foreground = tone switch { Tone.Ok => Brushes2.Ok, Tone.Warn => Brushes2.Warn, _ => Brushes2.Get("Accent") } };
        Motion.SetProgress(bar, done);
        Grid.SetColumn(bar, 1); g.Children.Add(bar);
        var c = new TextBlock { Text = count, Foreground = Brushes2.Get("Text"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 16, 0) };
        Grid.SetColumn(c, 2); g.Children.Add(c);
        var n = new TextBlock { Text = note, Foreground = Layout.ToneBrush(tone), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(n, 3); g.Children.Add(n);
        var chevron = new TextBlock { Text = "", Style = (Style)FindResource("Icon"), FontSize = 10, Foreground = Brushes2.Muted };
        Grid.SetColumn(chevron, 4); g.Children.Add(chevron);
        var b = new Button { Style = (Style)FindResource("RowButton"), Content = g, ToolTip = $"Open {title}" };
        System.Windows.Automation.AutomationProperties.SetName(b, title);
        b.Click += (_, _) => open();
        return b;
    }

    private static Border Spec(string label, string value, string? sub, bool last = false)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(104) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12.5 });
        var v = new StackPanel();
        v.Children.Add(new TextBlock { Text = value, Foreground = Brushes2.Get("Text.Strong"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(sub)) v.Children.Add(new TextBlock { Text = sub, Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        Grid.SetColumn(v, 1); g.Children.Add(v);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private static StackPanel Meter(string label, string value, double? fraction, double top = 0)
    {
        var sp = new StackPanel { Margin = new Thickness(0, top, 0, 0) };
        var head = new DockPanel();
        var v = new TextBlock { Text = value, Foreground = Brushes2.Get("Text.Strong"), FontSize = 12.5 };
        DockPanel.SetDock(v, Dock.Right);
        head.Children.Add(v);
        head.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12.5 });
        sp.Children.Add(head);
        if (fraction is { } f)
        {
            var bar = new ProgressBar { Maximum = 1, Value = Math.Clamp(f, 0, 1), Height = 4, Margin = new Thickness(0, 8, 0, 0), Foreground = f > 0.9 ? Brushes2.Bad : f > 0.75 ? Brushes2.Warn : Brushes2.Get("Accent") };
            sp.Children.Add(bar);
        }
        return sp;
    }

    private Border RecommendationRow(Tweak t, TweakState state, bool last)
    {
        var g = new Grid { Margin = new Thickness(16, 12, 12, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var name = new TextBlock { Foreground = Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap };
        name.Inlines.Add(new Run(t.Name) { FontWeight = FontWeights.SemiBold });
        name.Inlines.Add(new Run("   " + (t.Category?.Title ?? "")) { Foreground = Brushes2.Muted, FontSize = 12 });
        if (state.Status == TweakStatus.Partial) name.Inlines.Add(new Run("   Partly applied") { Foreground = Brushes2.Warn, FontSize = 12 });
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = t.Description, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        g.Children.Add(text);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(Layout.Button("Details", "Ghost", (_, _) =>
        {
            var page = t.Category?.Group == "app" ? t.Category.Id : "optimization";
            _main.Navigate(page);
            (_main.PageHost.Content as TweaksPage)?.ShowTweak(t.Id);
        }, "What it changes, the trade-off and how to undo it"));
        right.Children.Add(Layout.Button("Apply", "Secondary", async (s, _) =>
        {
            ((Button)s).IsEnabled = false;
            await TweakRunner.RunAsync(_main, "Dashboard", [t], [], _rows.Where(r => r.State.Status == TweakStatus.Applied).Select(r => r.Tweak.Id));
            Refresh();
        }));
        Grid.SetColumn(right, 1);
        g.Children.Add(right);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    private static StackPanel RecentRows(IReadOnlyList<OperationRecord> records)
    {
        var list = new StackPanel();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var g = new DockPanel { Margin = new Thickness(16, 10, 16, 10) };
            var (word, tone) = r.Outcome switch
            {
                OperationOutcome.Success => ("Done", Tone.Ok), OperationOutcome.Partial => ("Partial", Tone.Warn),
                OperationOutcome.Cancelled => ("Cancelled", Tone.Neutral), _ => ("Failed", Tone.Bad),
            };
            var pill = Layout.Pill(word, tone, string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail);
            pill.Margin = new Thickness(12, 0, 0, 0);
            DockPanel.SetDock(pill, Dock.Right);
            g.Children.Add(pill);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = r.Title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = r.Title });
            text.Children.Add(new TextBlock { Text = $"{r.Time:g}  ·  {r.Area}", Foreground = Brushes2.Muted, FontSize = 11.5, Margin = new Thickness(0, 2, 0, 0) });
            g.Children.Add(text);
            list.Children.Add(new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, i == records.Count - 1 ? 0 : 1), Child = g });
        }
        return list;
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
                var (note, tone) = attention > 0 ? ($"{attention} need attention", Tone.Warn)
                    : restart > 0 ? ("Restart to finish", Tone.Accent)
                    : unknown > 0 ? ($"{unknown} unverified", Tone.Neutral)
                    : ("Done", Tone.Ok);
                row = AreaRow(p.Title, report.InPlace, report.Applicable, $"{report.InPlace} / {report.Applicable}", note, tone, () => OpenPlaybook(p.Id));
                row.ToolTip = $"{report.InPlace} of {report.Applicable} actions that apply to this PC are in place (read from the registry and services). " +
                              $"{unknown} can't be verified here: commands, removals and scheduled tasks. Open the playbook and use Check status for a full check.";
            }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                row = AreaRow(p.Title, 0, 0, "", "Unknown", Tone.Warn, () => OpenPlaybook(p.Id));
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
