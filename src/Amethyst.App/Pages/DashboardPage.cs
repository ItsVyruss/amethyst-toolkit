using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Amethyst.Core;
using Amethyst.Core.Checkup;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Power;
using Amethyst.Core.Services;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>
/// This PC at a glance, what Amethyst has changed, and what still needs doing. The score and the problems are those of the last
/// scan, shown with its time; every other number is read from the PC when the page opens or Refresh is used. Nothing is polled.
/// </summary>
public sealed class DashboardPage : UserControl
{
    private const int RecommendedShown = 6;

    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly TextBlock _subtitle;
    private int _generation;
    private List<(Tweak Tweak, TweakState State)> _rows = [];
    private StackPanel _playbookRows = new();
    private readonly ScanPanel _scan = new();
    private ScanReport? _scanShown;

    private sealed record Area(TaxonomyNode Category, List<(Tweak Tweak, TweakState State)> Rows);

    private sealed record Reading(List<Area> Areas, SystemSummary Info, PowerPlan? Plan, List<PlaybookEntry> Playbooks, IReadOnlyList<OperationRecord> Recent,
        (ulong Used, ulong Total)? Memory, string Drive, Dictionary<string, TweakBackup> Backups, int ServiceBackups, List<HealthCheck> Health, string Profile, string Network, ResourceSample? Use);

    public DashboardPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Dashboard", "Reading this PC…");
        _subtitle = Layout.DescriptionOf(root);
        _body = new FillStack();
        body.Children.Add(_scan);
        body.Children.Add(_body);
        actions.Children.Add(Layout.Button("Refresh", "Secondary", (_, _) => Refresh(), "Read the PC again", "\uE72C"));
        Content = root;
        foreach (var height in new[] { 152, 280 })
            _body.Children.Add(new Border { Style = (Style)FindResource("Panel"), Height = height, Margin = new Thickness(0, 16, 0, 0), Opacity = 0.6 });
        Loaded += (_, _) => { ScanRunner.Changed += OnScan; Refresh(); };
        Unloaded += (_, _) => ScanRunner.Changed -= OnScan;
    }

    private void OnScan()
    {
        if (!ScanRunner.Running && ScanRunner.Last != _scanShown) Refresh();
    }

    public async void Refresh()
    {
        var generation = ++_generation;
        try
        {
            await BundledPlaybooks.Ready; // instant except on a fresh copy's first start
            var data = await Task.Run(Read);
            if (generation != _generation) return;
            Render(data);
            await FillPlaybooksAsync(data.Playbooks, generation);
        }
        catch (Exception ex)
        {
            Log.Error("Dashboard", ex);
            if (generation != _generation) return;
            _subtitle.Text = "This PC couldn't be read.";
            _body.Children.Clear();
            _body.Children.Add(Layout.Notice(ex.Message, Tone.Bad));
        }
    }

    private static Reading Read()
    {
        var engine = new TweakEngine();
        var areas = new List<Area>();
        // Each tweak counts once, in its main category.
        foreach (var g in MainWindow.Entries().Where(e => e.Tweak is { Kind: TweakKind.Toggle, Retired: false }).GroupBy(e => Taxonomy.Root(e.Path)).ToDictionary(g => g.Key, g => g.ToList())
                     .OrderBy(g => Taxonomy.Categories.ToList().FindIndex(c => c.Path == g.Key)))
            areas.Add(new Area(Taxonomy.Find(g.Key) ?? Taxonomy.UnsortedNode, g.Value.Select(e => (e.Tweak!, engine.Evaluate(e.Tweak!))).ToList()));
        var states = areas.SelectMany(a => a.Rows).ToDictionary(r => r.Tweak.Id, r => r.State);
        var applied = states.Values.Count(s => s.Status == TweakStatus.Applied);
        var drive = "Unknown";
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            drive = $"{d.Name.TrimEnd('\\')} {Maintenance.FormatBytes(d.AvailableFreeSpace)} free of {Maintenance.FormatBytes(d.TotalSize)}";
        }
        catch (IOException) { }
        return new(areas, SystemInfoService.Collect(), PowerService.ActivePlan(), PlaybookLibrary.All(), OperationHistory.Recent(5), Native.Memory(), drive,
            BackupStore.All(), ServiceBackups.All().Count, HealthChecks.Read(),
            applied == 0 ? "Windows Default" : TweakProfiles.Detect(states, TweakProfiles.All())?.Name ?? $"Custom ({applied} tweak{(applied == 1 ? "" : "s")})", Network(), Use());
    }

    /// <summary>One reading over half a second. The live view is the Resource Monitor.</summary>
    private static ResourceSample? Use()
    {
        using var s = new ResourceSampler();
        Thread.Sleep(500);
        return s.Read();
    }

    /// <summary>The adapter in use, with its link speed. Addresses are on the diagnostics page.</summary>
    private static string Network()
    {
        try
        {
            var n = System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces().FirstOrDefault(n => n.OperationalStatus == System.Net.NetworkInformation.OperationalStatus.Up
                && n.NetworkInterfaceType != System.Net.NetworkInformation.NetworkInterfaceType.Loopback && n.GetIPProperties().GatewayAddresses.Count > 0);
            return n == null ? "Not connected" : $"{n.Name}, {(n.Speed >= 1_000_000_000 ? $"{n.Speed / 1e9:0.#} Gbps" : $"{n.Speed / 1e6:0} Mbps")} ({n.Description})";
        }
        catch (Exception ex) { Log.Warn("Dashboard network: " + ex.Message); return "Unknown"; }
    }

    private void Render(Reading d)
    {
        _body.Children.Clear();
        _rows = d.Areas.SelectMany(a => a.Rows).ToList();
        var (applied, total, todoCount, attention) = TweakRunner.Count(_rows);
        var todo = _rows.Where(r => TweakRunner.IsTodo(r.Tweak, r.State)).ToList();
        _main.SetPending(todoCount);
        _subtitle.Text = $"Read from this PC at {DateTime.Now:t}.";
        _scanShown = ScanRunner.Last;

        _body.Children.Add(StatusStrip(d, applied, total, todoCount));
        _body.Children.Add(QuickAccess());

        var gpu = d.Info.Gpus.FirstOrDefault(g => g.NvidiaVersion != null) ?? d.Info.Gpus.FirstOrDefault();
        var facts = Layout.Facts([
            ("Windows", d.Info.Windows),
            ("Processor", $"{d.Info.Cpu} ({d.Info.Cores} cores, {d.Info.Threads} threads)"),
            ("Graphics", gpu == null ? "Not detected" : $"{gpu.Name}, driver {gpu.NvidiaVersion ?? gpu.DriverVersion}"),
            ("In use now", d.Use == null ? "" : string.Join(", ", new[] { d.Use.Cpu is { } c ? $"Processor {c:0}%" : null, d.Use.Gpu is { } gu ? $"GPU {gu:0}%" : null, d.Use.DiskActive is { } da ? $"disk {da:0}%" : null }.Where(x => x != null))),
            ("Memory", d.Memory is { } m ? $"{Maintenance.FormatBytes((long)m.Used)} in use of {Maintenance.FormatBytes((long)m.Total)}" : Maintenance.FormatBytes(d.Info.MemoryBytes)),
            ("System drive", d.Drive),
            ("Network", d.Network),
            ("Motherboard", d.Info.Motherboard),
            ("Power plan", d.Plan?.Name ?? "Unknown"),
            ("Tweak profile", d.Profile),
            ("Uptime", $"{(int)d.Info.Uptime.TotalDays}d {d.Info.Uptime.Hours}h {d.Info.Uptime.Minutes}m"),
        ], 112);

        var left = new StackPanel();
        if (_scanShown is { } scan) left.Children.Add(Attention(scan));
        UIElement header = todo.Count == 0 ? LinkTo("Browse the tweaks", "optimization") : TodoActions(todo);
        left.Children.Add(Layout.Section("Recommended tweaks", header, _scanShown == null ? 0 : Layout.SectionGap));
        if (todo.Count == 0) left.Children.Add(Layout.Empty("Every recommended tweak is applied.", "\uE73E"));
        else
        {
            var list = new StackPanel();
            var shown = todo.Take(RecommendedShown).ToList();
            for (var i = 0; i < shown.Count; i++) list.Children.Add(RecommendationRow(shown[i].Tweak, shown[i].State, i == shown.Count - 1));
            left.Children.Add(Layout.Panel(list));
        }
        left.Children.Add(Layout.Section("Recent changes", LinkTo("History", "history")));
        left.Children.Add(d.Recent.Count == 0 ? Layout.Empty("Nothing has been changed yet.", "\uE81C") : Layout.Panel(RecentRows(d.Recent)));

        var right = new StackPanel();
        right.Children.Add(Layout.Section("Checks", LinkTo("Diagnostics", "sysinfo"), 0));
        right.Children.Add(Layout.Panel(Checks(d.Health, attention)));

        right.Children.Add(Layout.Section("Applied by category"));
        var table = new StackPanel();
        foreach (var a in d.Areas)
        {
            var ok = a.Rows.Count(r => r.State.Status == TweakStatus.Applied);
            var n = a.Rows.Count(r => r.State.Status != TweakStatus.Unavailable);
            var rec = a.Rows.Count(r => TweakRunner.IsTodo(r.Tweak, r.State));
            var att = a.Rows.Count(r => r.State.Status is TweakStatus.Partial or TweakStatus.Error);
            var note = att > 0 ? ($"{att} need attention", Tone.Warn) : rec > 0 ? ($"{rec} recommended", Tone.Accent) : ("", Tone.Neutral);
            table.Children.Add(AreaRow(a.Category.Title, $"{ok} of {n}", note.Item1, note.Item2, () => _main.OpenCategory(a.Category.Path)));
        }
        _playbookRows = new StackPanel();
        foreach (var p in d.Playbooks) _playbookRows.Children.Add(AreaRow(p.Title, "", "Checking…", Tone.Neutral, () => OpenPlaybook(p.Id)));
        right.Children.Add(Layout.Panel(table));
        if (d.Playbooks.Count > 0)
        {
            right.Children.Add(Layout.Section("Playbooks", LinkTo("Open", "playbooks")));
            right.Children.Add(Layout.Panel(_playbookRows));
        }

        var columns = Layout.Columns(left, right, 3, 2, 900);
        columns.Margin = new Thickness(0, Layout.SectionGap, 0, 0);
        _body.Children.Add(columns);
        _body.Children.Add(Layout.Section("This PC", LinkTo("System Information", "sysinfo")));
        _body.Children.Add(facts);
        Motion.Reveal(_body, 120);
    }

    // ---------- Status ----------

    /// <summary>What the last scan found wrong, worst first. Comfort settings aren't problems, so they stay in PC Checker.</summary>
    private StackPanel Attention(ScanReport r)
    {
        const int shown = 5;
        var sp = new StackPanel();
        var all = r.Items.Where(i => i.IsProblem && !i.UserChoice && i.Area is not (CheckArea.Qol or CheckArea.Privacy)).OrderBy(ScanText.Order).ToList();
        sp.Children.Add(Layout.Section("Found by the last scan", LinkTo(all.Count > shown ? $"All {all.Count} in PC Checker" : "PC Checker", "checker"), 0));
        if (all.Count == 0)
        {
            sp.Children.Add(Layout.Empty(r.Score.Complete ? "Everything that applies here is in place." : "Nothing that could be checked needs attention. PC Checker lists what couldn't be read.", "\uE73E"));
            return sp;
        }
        var list = new StackPanel();
        for (var i = 0; i < Math.Min(shown, all.Count); i++)
            list.Children.Add(CheckRows.Row(_main, all[i], i == Math.Min(shown, all.Count) - 1, async x => await CheckRows.FixAsync(_main, [x], r.Playbook)));
        sp.Children.Add(Layout.Panel(list));
        return sp;
    }

    /// <summary>Six facts in one bar, split by thin lines. Each opens the page behind it.</summary>
    private Border StatusStrip(Reading d, int applied, int total, int todo)
    {
        var backups = d.Backups.Count + d.ServiceBackups;
        var last = d.Backups.Count > 0 ? d.Backups.Values.Max(b => b.Captured) : (DateTime?)null;
        var update = _main.AvailableUpdate;
        var playbookUpdates = d.Playbooks.Count(p => p.Update != null);
        var s = AppSettings.Current;
        var scan = ScanRunner.Last;
        var book = scan?.Playbook;
        var cells = new[]
        {
            Cell("Playbook", book == null ? "Not checked" : $"{book.Score.Applied} of {book.Score.Counted} verified", book != null ? $"{book.Title} {book.Version}" + (book.Score.Unverified > 0 ? $", {book.Score.Unverified} unable to verify" : "") : scan?.NoPlaybook ?? "Scan to compare it with this PC",
                book != null && book.Score.Applied < book.Score.Counted ? Tone.Warn : Tone.Neutral, "verify"),
            Cell("Master Profile", scan == null ? "Not checked" : $"{scan.Master.Applied} of {scan.Master.Included} in place", scan?.Master.LastApplied is { } ma ? $"Applied {ma:g}" : "One profile fitted to this PC", scan != null && scan.Master.Applied < scan.Master.Included ? Tone.Accent : Tone.Neutral, "master"),
            Cell("Applied tweaks", $"{applied} of {total}", d.Profile, Tone.Neutral, "applied"),
            Cell("Pending changes", todo.ToString(), todo == 0 ? "Nothing recommended is left" : "Recommended, not applied", todo == 0 ? Tone.Neutral : Tone.Accent, "pending"),
            Cell("Backups", backups.ToString(), last is { } t ? $"Latest {t:g}" : "Made before the first change", Tone.Neutral, "backups"),
            Cell("Updates", update?.Version ?? (s.LastUpdateError != null ? "Check failed" : s.LastUpdateCheck != null ? "Up to date" : "Not checked"),
                update != null ? "Ready to install" : playbookUpdates > 0 ? $"{playbookUpdates} playbook update{(playbookUpdates == 1 ? "" : "s")}" : $"Amethyst {AppInfo.Version}",
                update != null || playbookUpdates > 0 ? Tone.Accent : s.LastUpdateError != null ? Tone.Warn : Tone.Neutral, update == null && playbookUpdates > 0 ? "playbooks" : "updates"),
        };
        var g = new Grid();
        var shown = 0;
        void Arrange(double width)
        {
            var n = width < 680 ? 2 : 3;
            if (n == shown) return;
            shown = n;
            g.Children.Clear(); g.ColumnDefinitions.Clear(); g.RowDefinitions.Clear();
            for (var i = 0; i < n; i++) g.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i < cells.Length / n; i++) g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var i = 0; i < cells.Length; i++)
            {
                cells[i].BorderThickness = new Thickness(i % n == 0 ? 0 : 1, i >= n ? 1 : 0, 0, 0);
                Grid.SetColumn(cells[i], i % n); Grid.SetRow(cells[i], i / n);
                g.Children.Add(cells[i]);
            }
        }
        Arrange(1000);
        g.SizeChanged += (_, e) => { if (e.WidthChanged) Arrange(e.NewSize.Width); };
        var panel = Layout.Panel(g);
        panel.Margin = new Thickness(0, 16, 0, 0);
        return panel;
    }

    private Border Cell(string label, string value, string caption, Tone tone, string page)
    {
        var sp = new StackPanel { Margin = new Thickness(16, 11, 12, 12) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12 });
        sp.Children.Add(new TextBlock
        {
            Text = value, FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 2, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = tone == Tone.Neutral ? Brushes2.Get("Text.Strong") : Layout.ToneBrush(tone),
        });
        sp.Children.Add(new TextBlock { Text = caption, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = caption });
        var b = new Button { Style = (Style)FindResource("RowButton"), Content = sp, BorderThickness = new Thickness(0) };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{label}: {value}. {caption}");
        b.Click += (_, _) => _main.Navigate(page);
        return new Border { BorderBrush = Brushes2.Get("Border"), Child = b };
    }

    private StackPanel Checks(List<HealthCheck> health, int attention)
    {
        var s = AppSettings.Current;
        var all = health.ToList();
        all.Insert(0, attention == 0 ? new("Tweaks", HealthLevel.Ok, "None partly applied or unreadable") : new("Tweaks", HealthLevel.Warning, $"{attention} partly applied or unreadable"));
        all.Add(s.LastUpdateError != null ? new("Update check", HealthLevel.Warning, "The last one failed: " + s.LastUpdateError)
            : s.LastUpdateCheck is { } t ? new("Update check", HealthLevel.Ok, $"Last checked {t:g}") : new("Update check", HealthLevel.Info, "Never checked"));
        var list = new StackPanel();
        for (var i = 0; i < all.Count; i++)
        {
            var c = all[i];
            var (glyph, tone) = c.Level switch
            {
                HealthLevel.Ok => ("\uE73E", Tone.Ok), HealthLevel.Warning => ("\uE7BA", Tone.Warn), HealthLevel.Unknown => ("\uE9CE", Tone.Neutral), _ => ("\uE946", Tone.Neutral),
            };
            var row = new DockPanel { Margin = new Thickness(16, 9, 16, 9) };
            var icon = new TextBlock { Text = glyph, Style = (Style)FindResource("Icon"), FontSize = 13, Foreground = Layout.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
            DockPanel.SetDock(icon, Dock.Left);
            row.Children.Add(icon);
            var text = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text.Soft") };
            text.Inlines.Add(new Run(c.Title + "  ") { Foreground = Brushes2.Get("Text.Strong") });
            text.Inlines.Add(new Run(c.Detail));
            row.Children.Add(text);
            list.Children.Add(Layout.Line(row, i == all.Count - 1));
        }
        return list;
    }

    /// <summary>Favorites first, then what was used recently, then a few common places.</summary>
    private WrapPanel QuickAccess()
    {
        var l = UserLibrary.Current;
        var items = l.Favorites.Concat(l.Recent.Select(r => r.Id)).Concat(["tool:startup-apps", "tool:power-plans", "tool:net-diagnostics", "tool:monitor-cpu", "tool:driver-debloat", "tool:storage-settings"])
            .Distinct().Select(LibraryCatalog.Find).OfType<LibraryEntry>().Where(e => e.Tweak is not { Retired: true }).Take(6).ToList();
        var w = new WrapPanel { Margin = new Thickness(0, 14, 0, 0) };
        w.Children.Add(new TextBlock { Text = "Quick access", Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 6) });
        foreach (var e in items)
        {
            var b = Layout.Button(e.Name, "Secondary", (_, _) => _main.OpenItem(e.Id), $"{e.Breadcrumb}\n{e.Description}");
            b.Margin = new Thickness(0, 0, 8, 6);
            w.Children.Add(b);
        }
        var all = LinkTo("Favorites and collections", "library");
        all.VerticalAlignment = VerticalAlignment.Center;
        all.Margin = new Thickness(4, 0, 0, 6);
        w.Children.Add(all);
        return w;
    }

    // ---------- Rows ----------

    private Button LinkTo(string text, string page)
    {
        var b = new Button { Style = (Style)FindResource("Link"), Content = text };
        b.Click += (_, _) => _main.Navigate(page);
        return b;
    }

    private StackPanel TodoActions(List<(Tweak Tweak, TweakState State)> todo)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(Layout.Button(todo.Count > RecommendedShown ? $"Review all {todo.Count}" : "Review", "Ghost", (_, _) => _main.Navigate("pending"), "Pick which ones to apply"));
        sp.Children.Add(Layout.Button($"Apply {todo.Count}", "Primary", async (s, _) =>
        {
            ((Button)s).IsEnabled = false;
            await RunAsync(todo.Select(r => r.Tweak).ToList());
        }, "Shows the full list and asks before anything changes"));
        return sp;
    }

    private async Task RunAsync(IReadOnlyList<Tweak> tweaks)
    {
        await TweakRunner.RunAsync(_main, "Dashboard", tweaks, [], _rows.Where(r => r.State.Status == TweakStatus.Applied).Select(r => r.Tweak.Id));
        Refresh();
    }

    private Border RecommendationRow(Tweak t, TweakState state, bool last)
    {
        var g = new DockPanel { Margin = new Thickness(16, 9, 10, 9) };
        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(right, Dock.Right);
        right.Children.Add(Layout.Button("Details", "Ghost", (_, _) =>
        {
            _main.OpenItem(t.Id);
        }, "What it changes, the evidence, the trade-off and how to undo it"));
        right.Children.Add(Layout.Button("Apply", "Secondary", async (s, _) => { ((Button)s).IsEnabled = false; await RunAsync([t]); }));
        g.Children.Add(right);
        var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis };
        name.Inlines.Add(new Run(t.Name));
        name.Inlines.Add(new Run("   " + Taxonomy.Breadcrumb(LibraryCatalog.Find(t.Id)?.Path ?? Taxonomy.Unsorted)) { Foreground = Brushes2.Muted, FontSize = 12 });
        if (state.Status == TweakStatus.Partial) name.Inlines.Add(new Run("   Partly applied") { Foreground = Brushes2.Warn, FontSize = 12 });
        text.Children.Add(name);
        text.Children.Add(new TextBlock { Text = t.Description, Foreground = Brushes2.Muted, FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0), ToolTip = t.Description });
        g.Children.Add(text);
        return Layout.Line(g, last);
    }

    /// <summary>One area: name, how much is applied, and what's left. The whole row opens it.</summary>
    private Button AreaRow(string title, string count, string note, Tone tone, Action open)
    {
        var g = new Grid { Margin = new Thickness(16, 8, 12, 8) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(64) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), ToolTip = title });
        var n = new TextBlock { Text = note, Foreground = tone == Tone.Neutral ? Brushes2.Muted : Layout.ToneBrush(tone), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(n, 1); g.Children.Add(n);
        var c = new TextBlock { Text = count, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 12, 0) };
        Grid.SetColumn(c, 2); g.Children.Add(c);
        var chevron = new TextBlock { Text = "\uE76C", Style = (Style)FindResource("Icon"), FontSize = 9, Foreground = Brushes2.Muted };
        Grid.SetColumn(chevron, 3); g.Children.Add(chevron);
        var b = new Button { Style = (Style)FindResource("RowButton"), Content = g };
        System.Windows.Automation.AutomationProperties.SetName(b, $"{title}. {count} applied. {note}");
        b.Click += (_, _) => open();
        return b;
    }

    private static StackPanel RecentRows(IReadOnlyList<OperationRecord> records)
    {
        var list = new StackPanel();
        for (var i = 0; i < records.Count; i++)
        {
            var r = records[i];
            var g = new DockPanel { Margin = new Thickness(16, 9, 16, 9) };
            var (word, tone) = HistoryPage.OutcomeLabel(r.Outcome);
            var outcome = new TextBlock { Text = word, FontSize = 12, Foreground = tone == Tone.Ok ? Brushes2.Muted : Layout.ToneBrush(tone), Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = string.IsNullOrWhiteSpace(r.Detail) ? null : r.Detail };
            DockPanel.SetDock(outcome, Dock.Right);
            g.Children.Add(outcome);
            var when = new TextBlock { Text = r.Time.ToString("g"), Width = 128, FontSize = 12, Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(when, Dock.Left);
            g.Children.Add(when);
            g.Children.Add(new TextBlock { Text = r.Title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = $"{r.Area}: {r.Title}" });
            list.Children.Add(Layout.Line(g, i == records.Count - 1));
        }
        return list;
    }

    // ---------- Playbooks ----------

    /// <summary>
    /// Playbook state takes longer to read (registry and services), so it fills in afterwards. Scheduled tasks are
    /// left out here because reading them starts a process.
    /// </summary>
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
                var (note, tone) = attention > 0 ? ($"{attention} not in place", Tone.Neutral) : restart > 0 ? ("Restart to finish", Tone.Accent) : unknown > 0 ? ($"{unknown} unverified", Tone.Neutral) : ("", Tone.Neutral);
                row = AreaRow(p.Title, $"{report.InPlace} of {report.Applicable}", note, tone, () => OpenPlaybook(p.Id));
                row.ToolTip = $"{report.InPlace} of {report.Applicable} actions that apply to this PC are in place (read from the registry and services). " +
                              $"{unknown} can't be verified here: commands, removals and scheduled tasks. Open the playbook and use Check status for a full check.";
            }
            catch (Exception ex)
            {
                if (generation != _generation) return;
                row = AreaRow(p.Title, "", "Unknown", Tone.Warn, () => OpenPlaybook(p.Id));
                row.ToolTip = ex.Message;
                Log.Warn($"Dashboard: {p.Title}: {ex.Message}");
            }
            // A child can't be replaced through the indexer: WPF throws while the slot is in use.
            _playbookRows.Children.RemoveAt(i);
            _playbookRows.Children.Insert(i, row);
        }
    }

    private void OpenPlaybook(string id)
    {
        _main.Navigate("playbooks");
        (_main.PageHost.Content as PlaybooksPage)?.Select(id);
    }
}
