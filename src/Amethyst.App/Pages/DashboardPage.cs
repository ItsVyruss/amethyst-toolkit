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
    private const int RecommendedShown = 4;

    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly TextBlock _subtitle;
    private int _generation;
    private List<(Tweak Tweak, TweakState State)> _rows = [];
    private readonly ScanPanel _scan = new();
    private ScanReport? _scanShown;

    private sealed record Reading(List<(Tweak Tweak, TweakState State)> Rows, SystemSummary Info, PowerPlan? Plan, List<PlaybookEntry> Playbooks, IReadOnlyList<OperationRecord> Recent,
        (ulong Used, ulong Total)? Memory, (string Text, long Bytes) Modules, string Drive, Dictionary<string, TweakBackup> Backups, int ServiceBackups, List<HealthCheck> Health, string Profile);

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
        foreach (var height in new[] { 120, 280 })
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
        }
        catch (Exception ex)
        {
            Log.Error("Dashboard", ex);
            if (generation != _generation) return;
            _subtitle.Text = "This PC couldn't be read.";
            _body.Children.Clear();
            _body.Children.Add(Components.Failed("The dashboard couldn't be filled in.", ex, () => { Refresh(); return Task.CompletedTask; }));
        }
    }

    private static Reading Read()
    {
        // The drives answer slowly, so they are asked while the tweaks are read.
        var disks = Task.Run(DriveHealth);
        var engine = new TweakEngine();
        var rows = MainWindow.Entries().Where(e => e.Tweak is { Kind: TweakKind.Toggle, Retired: false }).Select(e => e.Tweak!).DistinctBy(t => t.Id).Select(t => (t, engine.Evaluate(t))).ToList();
        var states = rows.ToDictionary(r => r.t.Id, r => r.Item2);
        var applied = states.Values.Count(s => s.Status == TweakStatus.Applied);
        var drive = "Unknown";
        try
        {
            var d = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
            drive = $"{d.Name.TrimEnd('\\')} {Maintenance.FormatBytes(d.AvailableFreeSpace)} free of {Maintenance.FormatBytes(d.TotalSize)}";
        }
        catch (IOException) { }
        return new(rows, SystemInfoService.Collect(), PowerService.ActivePlan(), PlaybookLibrary.All(), OperationHistory.Recent(5), Native.Memory(), Modules(), drive,
            BackupStore.All(), ServiceBackups.All().Count, [.. disks.Result, .. HealthChecks.Read().Where(c => c.Title != "System disk")], // one of the drives already listed
            applied == 0 ? "Windows Default" : TweakProfiles.Detect(states, TweakProfiles.All())?.Name ?? $"Custom ({applied} tweak{(applied == 1 ? "" : "s")})");
    }

    /// <summary>How the memory is fitted: modules, type and the speed it runs at. Empty when the firmware doesn't say.</summary>
    private static (string Text, long Bytes) Modules()
    {
        try
        {
            var modules = MemoryModules.Read().Modules;
            if (modules.Count == 0) return ("", 0);
            var first = modules[0];
            var sizes = modules.All(m => m.Bytes == first.Bytes) ? $"{modules.Count} × {Maintenance.FormatBytes(first.Bytes)}" : string.Join(" + ", modules.Select(m => Maintenance.FormatBytes(m.Bytes)));
            return (string.Join(" ", new[] { sizes, first.Type, first.SpeedMts is { } mts ? $"at {mts} MT/s" : "" }.Where(x => x.Length > 0)), modules.Sum(m => m.Bytes));
        }
        catch (Exception ex) { Log.Warn("Dashboard memory: " + ex.Message); return ("", 0); }
    }

    /// <summary>One line when every drive is fine, and one for each that isn't.</summary>
    private static List<HealthCheck> DriveHealth()
    {
        try
        {
            var disks = StorageDevices.List();
            var bad = disks.Where(d => d.Health is not (DiskHealth.Good or DiskHealth.Unknown)).Select(d => new HealthCheck(d.Model, HealthLevel.Warning, d.HealthDetail)).ToList();
            var good = disks.Count(d => d.Health == DiskHealth.Good);
            if (bad.Count == 0 && disks.Count > 0) bad.Add(good > 0 ? new("Drives", HealthLevel.Ok, $"{good} of {disks.Count} report good health") : new("Drives", HealthLevel.Unknown, "None reports its health"));
            return bad;
        }
        catch (Exception ex) { Log.Warn("Dashboard drives: " + ex.Message); return [new("Drives", HealthLevel.Unknown, "Their health couldn't be read")]; }
    }

    private void Render(Reading d)
    {
        _body.Children.Clear();
        _rows = d.Rows;
        var (applied, total, todoCount, attention) = TweakRunner.Count(_rows);
        var todo = _rows.Where(r => TweakRunner.IsTodo(r.Tweak, r.State)).ToList();
        _main.SetPending(todoCount);
        _subtitle.Text = $"Read from this PC at {DateTime.Now:t}.";
        _scanShown = ScanRunner.Last;

        _body.Children.Add(StatusStrip(d, applied, total, todoCount));

        var gpu = d.Info.Gpus.FirstOrDefault(g => g.NvidiaVersion != null) ?? d.Info.Gpus.FirstOrDefault();
        var installed = Maintenance.FormatBytes(d.Modules.Bytes > 0 ? d.Modules.Bytes : d.Info.MemoryBytes);
        var use = d.Memory is { } m ? $"{installed}, {100.0 * m.Used / m.Total:0}% in use" : installed;
        var facts = Layout.Facts([
            ("Processor", $"{d.Info.Cpu} ({d.Info.Cores} cores, {d.Info.Threads} threads)"),
            ("Graphics", gpu?.Name ?? "Not detected"),
            ("Graphics driver", gpu == null ? "" : gpu.NvidiaVersion ?? gpu.DriverVersion),
            ("Memory", d.Modules.Text.Length > 0 ? $"{use} ({d.Modules.Text})" : use),
            ("Motherboard", d.Info.Motherboard),
            ("Windows", d.Info.Windows),
            ("System drive", d.Drive),
            ("Power plan", d.Plan?.Name ?? "Unknown"),
            ("Uptime", $"{(int)d.Info.Uptime.TotalDays}d {d.Info.Uptime.Hours}h {d.Info.Uptime.Minutes}m"),
        ], 112);

        var left = new StackPanel();
        left.Children.Add(Layout.Section("This PC", LinkTo("Hardware Intelligence", "sysinfo"), 0));
        left.Children.Add(facts);
        if (_scanShown is { } scan) left.Children.Add(Attention(scan));
        UIElement header = todo.Count == 0 ? LinkTo("Browse the tweaks", "optimization") : TodoActions(todo);
        left.Children.Add(Layout.Section("Recommended tweaks", header));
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
        right.Children.Add(Layout.Section("Health", LinkTo("PC Checker", "checker"), 0));
        right.Children.Add(Layout.Panel(Checks(d.Health, attention)));
        var (shortcuts, recent) = (Shortcuts(), Recent());
        right.Children.Add(Layout.Section(UserLibrary.Current.Favorites.Count > 0 ? "Favorites" : "Shortcuts", LinkTo("Edit favorites", "library")));
        right.Children.Add(Layout.Panel(Links(shortcuts)));
        if (recent.Count > 0)
        {
            right.Children.Add(Layout.Section("Recently used"));
            right.Children.Add(Layout.Panel(Links(recent)));
        }

        var columns = Layout.Columns(left, right, 3, 2, 900);
        columns.Margin = new Thickness(0, 20, 0, 0);
        _body.Children.Add(columns);
        Motion.Reveal(_body, 120);
    }

    // ---------- Status ----------

    /// <summary>What the last scan found wrong, worst first. Comfort settings aren't problems, so they stay in PC Checker.</summary>
    private StackPanel Attention(ScanReport r)
    {
        const int shown = 4;
        var sp = new StackPanel();
        var all = r.Items.Where(i => i.IsProblem && !i.UserChoice && i.Area is not (CheckArea.Qol or CheckArea.Privacy)).OrderBy(ScanText.Order).ToList();
        sp.Children.Add(Layout.Section("Found by the last scan", LinkTo(all.Count > shown ? $"All {all.Count} in PC Checker" : "PC Checker", "checker")));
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
            var n = width < 620 ? 2 : width < 1150 ? 3 : 6;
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
        panel.Margin = new Thickness(0, 12, 0, 0);
        return panel;
    }

    private Border Cell(string label, string value, string caption, Tone tone, string page)
    {
        var sp = new StackPanel { Margin = new Thickness(16, 8, 12, 9) };
        sp.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12 });
        sp.Children.Add(new TextBlock
        {
            Text = value, FontFamily = (FontFamily)FindResource("Font.Display"), FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 1, 0, 1), TextTrimming = TextTrimming.CharacterEllipsis,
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
        // What needs attention comes first.
        all = all.OrderBy(c => c.Level switch { HealthLevel.Warning => 0, HealthLevel.Unknown => 1, _ => 2 }).ToList();
        var list = new StackPanel();
        for (var i = 0; i < all.Count; i++)
            list.Children.Add(Components.StatusRow(all[i].Level switch { HealthLevel.Ok => Tone.Ok, HealthLevel.Warning => Tone.Warn, _ => Tone.Neutral }, all[i].Title, all[i].Detail, i == all.Count - 1, unknown: all[i].Level == HealthLevel.Unknown));
        return list;
    }

    private sealed record Shortcut(string Icon, string Title, string Place, Action Open, string Help);

    private Shortcut? ToPage(string key) => _main.Describe(key) is { } p ? new(p.Icon, p.Title, p.Place, () => _main.Navigate(key), $"Open {p.Title}") : null;

    private Shortcut ToItem(LibraryEntry e) => new(e.Tweak == null ? "\uE90F" : "\uE713", e.Name, Taxonomy.Find(Taxonomy.Root(e.Path))?.Title ?? "", () => _main.OpenItem(e.Id), $"{e.Breadcrumb}\n{e.Description}");

    /// <summary>The user's favorites, or a few places people go to most while there are none.</summary>
    private List<Shortcut> Shortcuts()
    {
        var favorites = UserLibrary.Current.Favorites.Select(LibraryCatalog.Find).OfType<LibraryEntry>().Where(e => e.Tweak is not { Retired: true }).Take(6).Select(ToItem).ToList();
        return favorites.Count > 0 ? favorites : new[] { "cat-gaming", "startup", "gpudebloat", "netdiag", "storage" }.Select(ToPage).OfType<Shortcut>().ToList();
    }

    /// <summary>The pages visited last, then the settings and tools used last.</summary>
    private List<Shortcut> Recent()
    {
        var l = UserLibrary.Current;
        return [.. l.Pages.Where(k => k != "dashboard").Select(ToPage).OfType<Shortcut>().Take(4),
            .. l.Recent.Select(r => LibraryCatalog.Find(r.Id)).OfType<LibraryEntry>().Where(e => e.Tweak is not { Retired: true }).Take(3).Select(ToItem)];
    }

    private static StackPanel Links(List<Shortcut> items)
    {
        var sp = new StackPanel();
        for (var i = 0; i < items.Count; i++) sp.Children.Add(Components.NavRow(items[i].Icon, items[i].Title, items[i].Place, items[i].Open, i == items.Count - 1, items[i].Help));
        return sp;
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
}
