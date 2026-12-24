using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.SystemInfo;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>Desktop programs on this PC. Read-only: Windows' own page uninstalls.</summary>
public sealed class InstalledAppsPage : UserControl
{
    private readonly ContentControl _list = new() { Focusable = false };
    private readonly TextBox _search;
    private List<InstalledApp>? _apps;
    private string _sort = "name";

    public InstalledAppsPage()
    {
        var (root, body, actions) = Layout.Page("Installed Apps", "Desktop programs with their size, version and publisher. Store apps are listed in Windows Settings, which also uninstalls both kinds.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the list again", "\uE72C"));
        actions.Children.Add(Layout.Button("Uninstall in Windows Settings", "Primary", (_, _) => Native.Open(ToolCatalog.Find("tool:installed-apps")!), "Opens Settings > Apps > Installed apps"));
        Content = root;
        var bar = new DockPanel();
        var box = Layout.SearchBox("Search programs and publishers", out _search, 290);
        _search.TextChanged += (_, _) => Render();
        DockPanel.SetDock(box, Dock.Right);
        bar.Children.Add(box);
        bar.Children.Add(Layout.Filters([("name", "By name", "Alphabetical"), ("size", "Largest first", "By the size the installer stated"), ("date", "Newest first", "By install or last update date")], k => { _sort = k; Render(); }));
        body.Children.Add(bar);
        body.Children.Add(_list);
        _list.Content = Layout.Empty("Reading the installed programs…", "\uE895");
        Loaded += async (_, _) => { if (_apps == null) await LoadAsync(); };
    }

    private async Task LoadAsync()
    {
        try { _apps = await Task.Run(InstalledApps.List); }
        catch (Exception ex) { Log.Error("Installed apps", ex); _list.Content = Layout.Notice("The programs couldn't be read. " + ex.Message, Tone.Bad); return; }
        Render();
    }

    private void Render()
    {
        if (_apps == null) return;
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var shown = _apps.Where(a => words.All(w => $"{a.Name} {a.Publisher}".Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        if (shown.Count == 0) { _list.Content = Layout.Empty(_apps.Count == 0 ? "No desktop programs were found." : "No program matches.", "\uE721"); return; }
        shown = _sort switch { "size" => shown.OrderByDescending(a => a.Bytes ?? -1).ToList(), "date" => shown.OrderByDescending(a => a.Installed ?? DateTime.MinValue).ToList(), _ => shown };
        var rows = new StackPanel();
        for (var i = 0; i < shown.Count; i++)
        {
            var a = shown[i];
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = a.Name, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = a.Name });
            text.Children.Add(new TextBlock { Text = a.Publisher.Length > 0 ? a.Publisher : "Publisher not stated", Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
            var side = new TextBlock { Text = _sort == "date" ? a.Installed?.ToString("d") ?? "No date" : a.Bytes is { } b ? Maintenance.FormatBytes(b) : "Size not stated", FontSize = 12.5, Foreground = Brushes2.Get("Text.Soft") };
            rows.Children.Add(Layout.Expandable(text, side, () => Layout.Detail(
            [
                ("Version", a.Version), ("Size", a.Bytes is { } s ? $"{Maintenance.FormatBytes(s)}, as its installer estimated" : "Its installer didn't state one"), ("Installed or updated", a.Installed?.ToString("d") ?? ""),
                ("Folder", a.Location), ("Installed for", a.PerUser ? "You only" : "Everyone on this PC"),
            ], 150), a.Name, i == shown.Count - 1));
        }
        var sp = new StackPanel();
        sp.Children.Add(Layout.Section($"{shown.Count} program{(shown.Count == 1 ? "" : "s")}, {Maintenance.FormatBytes(shown.Sum(a => a.Bytes ?? 0))} in total as stated", 12));
        sp.Children.Add(Layout.Panel(rows));
        _list.Content = sp;
    }
}

/// <summary>What runs on a schedule. Read-only: Task Scheduler makes changes.</summary>
public sealed class ScheduledTasksPage : UserControl
{
    private readonly ContentControl _list = new() { Focusable = false };
    private readonly WrapPanel _filterHost = new();
    private readonly TextBox _search;
    private List<ScheduledTask>? _tasks;
    private string _filter = "other";

    public ScheduledTasksPage()
    {
        var (root, body, actions) = Layout.Page("Scheduled Tasks", "What Windows and other programs run on a schedule. Read-only: to stop a task, disable it in Task Scheduler rather than deleting it, so it can be turned back on.");
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the tasks again", "\uE72C"));
        actions.Children.Add(Layout.Button("Open Task Scheduler", "Primary", (_, _) => Native.Open(ToolCatalog.Find("tool:task-scheduler")!)));
        Content = root;
        var bar = new DockPanel();
        var box = Layout.SearchBox("Search tasks and programs", out _search, 290);
        _search.TextChanged += (_, _) => Render();
        box.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(box, Dock.Right);
        bar.Children.Add(box);
        bar.Children.Add(_filterHost);
        body.Children.Add(bar);
        body.Children.Add(_list);
        _list.Content = Layout.Empty("Asking the Task Scheduler…", "\uE895");
        Loaded += async (_, _) => { if (_tasks == null) await LoadAsync(); };
    }

    private async Task LoadAsync()
    {
        try { _tasks = await Task.Run(ScheduledTasks.List); }
        catch (Exception ex) { Log.Error("Scheduled tasks", ex); _list.Content = Layout.Notice("The tasks couldn't be read. " + ex.Message, Tone.Bad); return; }
        _filter = "other";
        _filterHost.Children.Clear();
        _filterHost.Children.Add(Layout.Filters(
        [
            ("other", $"Other programs  {_tasks.Count(t => !t.IsWindows)}", "Added by programs you installed: updaters, launchers and helpers"),
            ("windows", $"Windows  {_tasks.Count(t => t.IsWindows)}", "Windows' own upkeep. Best left alone"),
            ("off", $"Turned off  {_tasks.Count(t => !t.Enabled)}", "Tasks that are disabled"),
        ], k => { _filter = k; Render(); }));
        Render();
    }

    private void Render()
    {
        if (_tasks == null) return;
        var words = _search.Text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // A search looks through every task, whichever filter is on.
        var shown = _tasks.Where(t => words.Length > 0 ? words.All(w => $"{t.Name} {t.Runs} {t.Author} {t.About}".Contains(w, StringComparison.OrdinalIgnoreCase))
            : _filter switch { "windows" => t.IsWindows, "off" => !t.Enabled, _ => !t.IsWindows }).ToList();
        if (shown.Count == 0) { _list.Content = Layout.Empty(words.Length > 0 ? "No task matches." : "Nothing here.", "\uE721"); return; }
        var rows = new StackPanel { Margin = new Thickness(0) };
        for (var i = 0; i < shown.Count; i++)
        {
            var t = shown[i];
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = t.Name, Foreground = Brushes2.Get(t.Enabled ? "Text.Strong" : "Text.Soft"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = t.Name });
            text.Children.Add(new TextBlock { Text = t.Triggers, Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
            var state = new TextBlock { Text = !t.Enabled ? "Turned off" : t.Running ? "Running" : "On", FontSize = 12.5, Foreground = t.Running ? Brushes2.Accent : t.Enabled ? Brushes2.Get("Text.Soft") : Brushes2.Muted };
            rows.Children.Add(Layout.Expandable(text, state, () => Layout.Detail(
            [
                ("What it does", t.About), ("Runs", t.Runs), ("Made by", t.Author), ("Last run", t.LastRun is { } l ? $"{l:g}. {ScheduledTasks.Result(t)}" : "Never"),
                ("Next run", t.Enabled && t.NextRun is { } n ? n.ToString("g") : ""), ("In Task Scheduler", t.Folder + t.Name),
            ]), t.Name, i == shown.Count - 1));
        }
        var panel = Layout.Panel(rows);
        panel.Margin = new Thickness(0, 14, 0, 0);
        var sp = new StackPanel();
        sp.Children.Add(panel);
        var note = Layout.Muted("Tasks that only administrators may see are not listed.", 12);
        note.Margin = new Thickness(0, 10, 0, 0);
        sp.Children.Add(note);
        _list.Content = sp;
    }
}

/// <summary>What Windows Update did, from its own records. Looking never starts a check or a download.</summary>
public sealed class UpdateStatusPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public UpdateStatusPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Windows Update Status", "From Windows' own records on this PC. Opening this page doesn't check for updates or download anything.");
        _body = body;
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the records again", "\uE72C"));
        actions.Children.Add(Layout.Button("Open Windows Update", "Primary", (_, _) => _main.OpenTool(ToolCatalog.Find("tool:windows-update")!), "Check for updates or pause them in Windows Settings"));
        Content = root;
        _body.Children.Add(Layout.Empty("Reading Windows Update's records…", "\uE895"));
        var loaded = false;
        Loaded += async (_, _) => { if (!loaded) { loaded = true; await LoadAsync(); } };
    }

    private async Task LoadAsync()
    {
        UpdateState s;
        List<string> restart;
        try { (s, restart) = await Task.Run(() => (UpdateStatus.Read(), PendingRestart.Reasons())); }
        catch (Exception ex)
        {
            Log.Error("Windows Update status", ex);
            _body.Children.Clear();
            _body.Children.Add(Layout.Notice("Windows Update's records couldn't be read; its service may be turned off. " + ex.Message, Tone.Warn));
            return;
        }
        _body.Children.Clear();
        if (restart.Count > 0)
        {
            var n = Layout.Notice($"Restart needed {string.Join(" and ", restart)}. Save your work, then restart from the Start menu.", Tone.Warn);
            n.Margin = new Thickness(0, 0, 0, 16);
            _body.Children.Add(n);
        }
        _body.Children.Add(Layout.Facts(
        [
            ("Last check", s.LastCheck?.ToString("g") ?? "Not recorded"), ("Last installation", s.LastInstall?.ToString("g") ?? "Not recorded"),
            ("Paused", s.PausedUntil is { } p ? $"Until {p:d}. Security updates are paused too." : "No"), ("Restart waiting", restart.Count > 0 ? "Yes" : "No"),
        ]));
        var failed = s.History.Where(h => h.Outcome == UpdateOutcome.Failed).ToList();
        // A failure that a later attempt fixed is history, not a problem.
        var open = failed.Where(f => !s.History.Any(h => h.Title == f.Title && h.Date > f.Date && h.Outcome is UpdateOutcome.Installed or UpdateOutcome.InstalledWithErrors)).DistinctBy(f => f.Title).ToList();
        if (open.Count > 0) { _body.Children.Add(Layout.Section("Failed and not installed since")); _body.Children.Add(Rows(open)); }
        _body.Children.Add(Layout.Section("Recent updates"));
        _body.Children.Add(s.History.Count == 0 ? Layout.Empty("No updates are recorded. Clearing the update cache or resetting Windows Update empties this list.", "\uE895") : Rows(s.History.DistinctBy(h => (h.Title, h.Outcome, h.Date.Date)).ToList())); // Store packages repeat many times a day
    }

    private static Border Rows(List<UpdateEvent> events)
    {
        var rows = new StackPanel();
        for (var i = 0; i < events.Count; i++)
        {
            var e = events[i];
            var (word, tone) = e.Outcome switch { UpdateOutcome.Installed => ("Installed", Tone.Ok), UpdateOutcome.InstalledWithErrors => ("Installed with errors", Tone.Warn), UpdateOutcome.Failed => ("Failed", Tone.Bad), _ => ("Not finished", Tone.Neutral) };
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = e.Title, Foreground = Brushes2.Get("Text"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = e.Title });
            text.Children.Add(new TextBlock { Text = e.Date.ToString("g"), Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
            rows.Children.Add(Layout.Expandable(text, Layout.Pill(word, tone), () => Layout.Detail(
                [("Update", e.Title), ("When", e.Date.ToString("f")), ("What went wrong", e.Outcome is UpdateOutcome.Failed or UpdateOutcome.InstalledWithErrors ? UpdateStatus.Explain(e.Error) : "")]), e.Title, i == events.Count - 1));
        }
        return Layout.Panel(rows);
    }
}
