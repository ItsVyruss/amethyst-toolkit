using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Checkup;
using Amethyst.Core.Infrastructure;

namespace Amethyst.App.Pages;

/// <summary>The results of the last scan, by category and down to the single setting, and the fixes for them.</summary>
public sealed class CheckerPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _results = new();
    private readonly HashSet<string> _ticked = [];
    private readonly Button _export;
    private ScanReport? _shown;
    private string _filter = "all", _search = "";
    private Button? _apply;
    private StackPanel _areas = new();

    public CheckerPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("PC Checker", "Reads this PC and compares it with the playbook, documented BIOS values and a few checks of its own. Nothing changes until you choose a fix and confirm it.");
        _export = Layout.Button("Save report", "Secondary", (_, _) => { if (_shown != null) CheckRows.Save(_main, "PC Checker", ScanText.Report(_shown)); }, "Everything the scan found, as a text file", "\uE74E");
        actions.Children.Add(_export);
        body.Children.Add(new ScanPanel());
        body.Children.Add(_results);
        Content = root;
        Loaded += (_, _) => { ScanRunner.Changed += Refresh; Refresh(); };
        Unloaded += (_, _) => ScanRunner.Changed -= Refresh;
    }

    /// <summary>Shows only the checks with these words in them (from search).</summary>
    public void ShowText(string text) { _search = text; _filter = "all"; if (_shown != null) Build(_shown); }

    private void Refresh()
    {
        _results.IsEnabled = !ScanRunner.Running;
        if (ScanRunner.Running) return;
        var r = ScanRunner.Last;
        _export.IsEnabled = r != null;
        if (r != null && r != _shown) Build(r);
        else if (r == null && _results.Children.Count == 0)
        {
            _results.Children.Add(Layout.Section("What it checks"));
            var list = new StackPanel();
            var areas = Enum.GetValues<CheckArea>();
            foreach (var a in areas) list.Children.Add(Layout.Row(CheckText.Title(a), CheckText.About(a), a == areas[^1]));
            _results.Children.Add(Layout.Panel(list));
        }
    }

    private void Build(ScanReport r)
    {
        if (r != _shown)
        {
            _ticked.Clear();
            foreach (var i in r.Items.Where(i => i.Suggested)) _ticked.Add(i.Id);
        }
        _shown = r;
        _results.Children.Clear();

        if (r.NoPlaybook != null)
        {
            var n = Layout.Notice(r.NoPlaybook, Tone.Warn, Layout.Button("Open Playbooks", "Secondary", (_, _) => _main.Navigate("playbooks")));
            n.Margin = new Thickness(0, 16, 0, 0);
            _results.Children.Add(n);
        }
        if (DateTime.Now - r.Finished > TimeSpan.FromDays(1) || r.Finished < Core.Bios.BiosStore.BootTime)
        {
            var n = Layout.Notice($"These results are from {r.Finished:g}. Scan again to see how the PC is now.");
            n.Margin = new Thickness(0, 16, 0, 0);
            _results.Children.Add(n);
        }

        var search = Layout.SearchBox("Filter by name or value", out var box, 240);
        box.Text = _search;
        var pending = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        pending.Tick += (_, _) => { pending.Stop(); _search = box.Text.Trim(); FillAreas(); };
        box.TextChanged += (_, _) => { pending.Stop(); pending.Start(); };
        _results.Children.Add(Layout.Section("Results", search));

        var bar = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        _apply = Layout.Button("Apply ticked", "Primary", async (_, _) => await FixAsync(r.Items.Where(i => _ticked.Contains(i.Id)).ToList()), "Shows every change and asks before anything happens");
        _apply.VerticalAlignment = VerticalAlignment.Top;
        DockPanel.SetDock(_apply, Dock.Right);
        bar.Children.Add(_apply);
        var filters = Layout.Filters(Filters.Select(f => (f.Key, $"{f.Label} ({r.Items.Count(f.Match)})", f.Tip)), k => { _filter = k; FillAreas(); });
        foreach (var chip in filters.Children.OfType<RadioButton>().Where((_, n) => Filters[n].Key == _filter)) chip.IsChecked = true;
        bar.Children.Add(filters);
        _results.Children.Add(bar);
        _areas = new StackPanel();
        _results.Children.Add(_areas);
        var note = Layout.Muted("Ticked for you: settings that are simply missing. Comfort settings, values somebody chose and conflicts are never ticked for you. Entries that only confirm a Windows default or that something was removed pass on a clean PC too, so the scores leave them out unless they fail. BIOS changes are made on the BIOS page, with a confirmation of their own.", 12);
        note.Margin = new Thickness(2, 10, 0, 0);
        _results.Children.Add(note);
        FillAreas();
        CountTicked();
    }

    private static readonly (string Key, string Label, string Tip, Func<CheckItem, bool> Match)[] Filters =
    [
        ("all", "All", "Every check", _ => true),
        ("todo", "Needs attention", "Not applied, set differently or in conflict", i => i.IsProblem && !i.UserChoice),
        ("ok", "Applied", "Read back and right", i => i.Status == CheckStatus.Applied && !i.UserChoice),
        ("choice", "Your choice", "A matter of taste: shown, never counted", i => i.UserChoice),
        ("unknown", "Unable to verify", "Couldn't be read. Neither passed nor failed", i => i.Status == CheckStatus.Unverifiable && !i.UserChoice && !i.OneTime),
        ("na", "Unsupported", "For other hardware or another Windows version", i => i.Status == CheckStatus.Unsupported && !i.UserChoice),
    ];

    private void FillAreas()
    {
        _areas.Children.Clear();
        var match = Filters.First(f => f.Key == _filter).Match;
        var narrowed = _filter != "all" || _search.Length > 0;
        bool Has(CheckItem i) => match(i) && (_search.Length == 0 || i.Title.Contains(_search, StringComparison.OrdinalIgnoreCase) || i.Current.Contains(_search, StringComparison.OrdinalIgnoreCase) || i.Expected.Contains(_search, StringComparison.OrdinalIgnoreCase));
        var shown = _shown!.Areas.Select(a => (Area: a, Items: a.Items.Where(Has).OrderBy(ScanText.Order).ToList())).Where(a => !narrowed || a.Items.Count > 0).ToList();
        if (shown.Count == 0) { _areas.Children.Add(Layout.Empty(_filter == "todo" && _search.Length == 0 ? "Nothing that could be checked needs attention." : "No check matches.", "\uE73E")); return; }
        var list = new StackPanel();
        for (var n = 0; n < shown.Count; n++) list.Children.Add(AreaRow(shown[n].Area, shown[n].Items, narrowed, n == shown.Count - 1));
        _areas.Children.Add(Layout.Panel(list));
    }

    private Border AreaRow(AreaResult a, List<CheckItem> items, bool open, bool last)
    {
        var text = new StackPanel { Margin = new Thickness(0, 2, 0, 2) };
        text.Children.Add(new TextBlock { Text = CheckText.Title(a.Area), Style = (Style)FindResource("SectionTitle"), FontSize = 13.5 });
        text.Children.Add(new TextBlock { Text = a.Unavailable ?? CheckText.About(a.Area), Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 16, 0) });
        var counts = string.Join("  ·  ", new[]
        {
            $"{a.Completed} checked", $"{a.InPlace} in place", a.Recommended > 0 ? $"{a.Recommended} recommended" : null, a.Items.Count(i => i.UserChoice) is > 0 and var c ? $"{c} your choice" : null,
            a.Count(CheckStatus.Unsupported) is > 0 and var u ? $"{u} unsupported" : null, a.Unverified > 0 ? $"{a.Unverified} unable to verify" : null,
        }.Where(x => x != null));
        if (a.Items.Count > 0) text.Children.Add(new TextBlock { Text = counts, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });

        var side = new StackPanel { Orientation = Orientation.Horizontal };
        if (a.Area == CheckArea.Bios) side.Children.Add(Layout.Button(a.Items.Count == 0 ? "Open BIOS" : "Review", "Secondary", (_, _) => _main.Navigate("bios")));
        else if (a.Score.Percent is { } p) side.Children.Add(new TextBlock { Text = p + "%", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Brushes2.Get(a.Recommended == 0 ? "Status.Ok" : "Text.Strong"), ToolTip = a.Score.Working, VerticalAlignment = VerticalAlignment.Center });
        return Layout.Expandable(text, side, () => items.Count == 0
                ? Layout.Muted(a.Unavailable ?? "Nothing to check here on this PC.", 12.5)
                : new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Child = CheckRows.List(items, ItemRow) },
            CheckText.Title(a.Area), last, open);
    }

    private Border ItemRow(CheckItem i, bool last) => CheckRows.Row(_main, i, last, x => FixAsync([x]), (_ticked.Contains(i.Id), on => { if (on) _ticked.Add(i.Id); else _ticked.Remove(i.Id); CountTicked(); }));

    private void CountTicked()
    {
        if (_apply == null) return;
        _apply.IsEnabled = _ticked.Count > 0;
        _apply.Content = _ticked.Count > 0 ? $"Apply {_ticked.Count} ticked" : "Nothing ticked";
        System.Windows.Automation.AutomationProperties.SetName(_apply, (string)_apply.Content);
    }

    private async Task FixAsync(IReadOnlyList<CheckItem> items)
    {
        try { await CheckRows.FixAsync(_main, items, _shown?.Playbook); }
        catch (Exception ex) { Log.Error("PC Checker fix", ex); Dialog.Show(_main, "The change couldn't be made", ex.Message, DialogKind.Error); }
    }
}
