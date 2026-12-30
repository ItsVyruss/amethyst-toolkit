using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Checkup;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;

namespace Amethyst.App.Pages;

/// <summary>A playbook entry by entry: whether it exists, was chosen, was recorded as run, and what this PC says about it now.</summary>
public sealed class VerifyPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;
    private readonly Button _again, _export;
    private readonly ComboBox _pick = new() { MinWidth = 180, Margin = new Thickness(8, 0, 0, 0), Visibility = Visibility.Collapsed };
    private List<PlaybookEntry> _playbooks = [];
    private PlaybookVerification? _shown;
    private StackPanel _list = new();
    private string _filter = "used", _search = "";
    private int? _action;
    private int _generation;

    public VerifyPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Playbook Verification", "What the playbook asks for, and what this PC says about each entry. That a playbook was imported or has run is never taken as proof.");
        _body = body;
        System.Windows.Automation.AutomationProperties.SetName(_pick, "Playbook");
        actions.Children.Add(_pick);
        _export = Layout.Button("Save report", "Secondary", (_, _) => { if (_shown != null) CheckRows.Save(_main, "Playbook verification", ScanText.Report(_shown)); }, "Every entry with its state, as a text file", "\uE74E");
        _again = Layout.Button("Verify now", "Primary", async (_, _) => await VerifyAsync(), "Reads the PC again. Changes nothing.", "\uE72C");
        _export.IsEnabled = false;
        actions.Children.Add(_export);
        actions.Children.Add(_again);
        Content = root;
        Loaded += async (_, _) => await OpenAsync();
        Unloaded += (_, _) => _generation++;
    }

    /// <summary>From search: "a:12" is an action of the playbook, "t:name" an entry of its tweak list.</summary>
    public void ShowEntry(string id)
    {
        _filter = "every";
        if (id.StartsWith("a:", StringComparison.Ordinal) && int.TryParse(id[2..], out var n)) (_action, _search) = (n, "");
        else (_action, _search) = (null, id[2..]);
        if (_shown != null) Build(_shown);
    }

    private async Task OpenAsync()
    {
        await BundledPlaybooks.Ready;
        _playbooks = PlaybookLibrary.All().ToList();
        if (_playbooks.Count == 0)
        {
            _again.IsEnabled = false;
            _body.Children.Clear();
            _body.Children.Add(Layout.Empty("No playbook is in the library. Import one on the Playbooks page to check this PC against it.", "\uE7B8"));
            return;
        }
        if (_pick.Items.Count == 0)
        {
            foreach (var p in _playbooks) _pick.Items.Add(new ComboBoxItem { Content = $"{p.Title} {p.ActiveVersion}", Tag = p.Id });
            var id = ScanRunner.Last?.Playbook?.PlaybookId ?? PcScan.Choose()?.Id;
            _pick.SelectedIndex = Math.Max(0, _playbooks.FindIndex(p => p.Id == id));
            _pick.Visibility = _playbooks.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            _pick.SelectionChanged += async (_, _) => await VerifyAsync();
        }
        // The scan has just read the same thing. Anything older is read again.
        var chosen = _playbooks[_pick.SelectedIndex];
        if (ScanRunner.Last is { Playbook: { } v } r && v.PlaybookId == chosen.Id && v.Version == chosen.ActiveVersion && DateTime.Now - r.Finished < TimeSpan.FromMinutes(10)) Build(v);
        else await VerifyAsync();
    }

    private async Task VerifyAsync()
    {
        var mine = ++_generation;
        var entry = _playbooks[_pick.SelectedIndex];
        _again.IsEnabled = _export.IsEnabled = false;
        _body.Children.Clear();
        var bar = new ProgressBar { Maximum = 1, Margin = new Thickness(0, 12, 0, 0) };
        var text = Layout.Muted($"Reading {entry.Title} {entry.ActiveVersion} and this PC…");
        var busy = new StackPanel { Margin = new Thickness(16, 14, 16, 16) };
        busy.Children.Add(text);
        busy.Children.Add(bar);
        _body.Children.Add(Layout.Panel(busy));
        var progress = new Progress<(int Done, int Of)>(p => { if (mine == _generation && p.Of > 0) { bar.Value = (double)p.Done / p.Of; text.Text = $"Checking entry {p.Done} of {p.Of}"; } });
        try
        {
            var v = await Task.Run(() =>
            {
                var pc = new WindowsReader();
                pc.Warm();
                return PcScan.VerifyPlaybook(entry, pc, progress: (d, o) => { if (d % 20 == 0) ((IProgress<(int, int)>)progress).Report((d, o)); });
            });
            if (mine == _generation) Build(v);
        }
        catch (Exception ex)
        {
            Log.Error("Playbook verification", ex);
            if (mine != _generation) return;
            _body.Children.Clear();
            _body.Children.Add(Layout.Notice("The playbook couldn't be checked: " + ex.Message, Tone.Bad));
        }
        finally { if (mine == _generation) _again.IsEnabled = true; }
    }

    private static readonly (string Key, string Label, string Tip, Func<PlaybookCheck, bool> Match)[] Filters =
    [
        ("used", "Selected", "Entries of the chosen options that apply here", c => c.Selected && c.ReplacedBy == null),
        ("todo", "Not in place", "Missing, set differently or in conflict", c => c.Selected && c.ReplacedBy == null && c.Item.IsProblem),
        ("ok", "Verified", "Read back and right", c => c.Selected && c.ReplacedBy == null && c.Item.Status == CheckStatus.Applied),
        ("unknown", "Unable to verify", "Neither passed nor failed", c => c.Selected && c.ReplacedBy == null && c.Item.Status == CheckStatus.Unverifiable && !c.Item.OneTime),
        ("na", "Unsupported", "For other hardware or another Windows version", c => c.Selected && c.ReplacedBy == null && c.Item.Status == CheckStatus.Unsupported),
        ("off", "Not selected", "Options that weren't chosen, or replaced by a later entry. Not counted", c => !c.Selected || c.ReplacedBy != null),
        ("every", "All", "Everything in the playbook", _ => true),
    ];

    private void Build(PlaybookVerification v)
    {
        _shown = v;
        _export.IsEnabled = _again.IsEnabled = true;
        _body.Children.Clear();

        var head = new Grid { Margin = new Thickness(20, 16, 20, 16) };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.ColumnDefinitions.Add(new ColumnDefinition());
        head.Children.Add(new TextBlock
        {
            Text = v.Score.Percent is { } p ? p + "%" : "\u2013", FontFamily = (System.Windows.Media.FontFamily)FindResource("Font.Display"), FontSize = 32, FontWeight = FontWeights.SemiBold,
            Foreground = Brushes2.Get("Text.Strong"), VerticalAlignment = VerticalAlignment.Center, MinWidth = 84, Margin = new Thickness(0, 0, 20, 0),
        });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = $"{v.Title} {v.Version}" + (v.FullyVerified ? ": every entry verified" : ""), Style = (Style)FindResource("SectionTitle") });
        text.Children.Add(new TextBlock { Text = v.Score.Working, Foreground = Brushes2.Get("Text.Soft"), FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        text.Children.Add(new TextBlock { Text = $"Checked {v.Checked:g}. {v.OptionsOrigin}", Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(text, 1);
        head.Children.Add(text);
        _body.Children.Add(Layout.Panel(head));
        foreach (var w in v.Problems.Take(3)) { var n = Layout.Notice(w, Tone.Warn); n.Margin = new Thickness(0, 10, 0, 0); _body.Children.Add(n); }

        _body.Children.Add(Layout.Section("From the playbook to this PC"));
        var stages = ScanText.Stages(v);
        var table = new StackPanel();
        for (var i = 0; i < stages.Count; i++)
        {
            var g = new Grid { Margin = new Thickness(16, 8, 16, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
            g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = stages[i].Label, Foreground = Brushes2.Get("Text") });
            var value = new TextBlock { Text = stages[i].Value, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold };
            Grid.SetColumn(value, 1); g.Children.Add(value);
            var note = new TextBlock { Text = stages[i].Note, Foreground = Brushes2.Muted, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(note, 2); g.Children.Add(note);
            table.Children.Add(Layout.Line(g, i == stages.Count - 1));
        }
        _body.Children.Add(Layout.Panel(table));

        var search = Layout.SearchBox("Filter by name or value", out var box, 240);
        box.Text = _search;
        var pending = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        pending.Tick += (_, _) => { pending.Stop(); _search = box.Text.Trim(); _action = null; Fill(); };
        box.TextChanged += (_, _) => { pending.Stop(); pending.Start(); };
        _body.Children.Add(Layout.Section("Entries", search));
        var filters = Layout.Filters(Filters.Select(f => (f.Key, $"{f.Label} ({v.Checks.Count(f.Match)})", f.Tip)), k => { _filter = k; _action = null; Fill(); });
        var action = _action;
        foreach (var chip in filters.Children.OfType<RadioButton>().Where((_, n) => Filters[n].Key == _filter)) chip.IsChecked = true;
        _action = action;
        _body.Children.Add(filters);
        _list = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
        _body.Children.Add(_list);
        Fill();
        Motion.Reveal(_body, 120);
    }

    private void Fill()
    {
        _list.Children.Clear();
        var match = Filters.First(f => f.Key == _filter).Match;
        var by = new Dictionary<string, PlaybookCheck>();
        foreach (var c in _shown!.Checks.Where(match).Where(c => _action == null || c.Action == _action)
                     .Where(c => _search.Length == 0 || c.Item.Title.Contains(_search, StringComparison.OrdinalIgnoreCase) || c.Item.Current.Contains(_search, StringComparison.OrdinalIgnoreCase) || c.File.Contains(_search, StringComparison.OrdinalIgnoreCase)))
            by[c.Item.Id] = c;
        var items = by.Values.Select(c => c.Item).OrderBy(ScanText.Order).ToList();
        if (items.Count == 0) { _list.Children.Add(Layout.Empty(_filter == "todo" && _search.Length == 0 ? "Every entry that could be checked is in place." : "No entry matches.", "\uE73E")); return; }
        _list.Children.Add(Layout.Panel(CheckRows.List(items, (i, last) =>
        {
            var c = by[i.Id];
            return CheckRows.Row(_main, c.Selected && c.ReplacedBy == null ? i : i with { Fix = FixKind.None, FixText = "" }, last, FixAsync, more:
            [
                ("Playbook file", $"{c.File}, action {c.Action + 1}"), ("Option", c.Option.Length > 0 ? c.Option : "Always applies"),
                ("Selected", c.ReplacedBy != null ? "Yes, but a later entry sets the same thing: " + c.ReplacedBy : c.Selected ? "Yes" : "No, so it isn't expected here"),
                ("Recorded as applied", c.Recorded ? $"Yes, by {_shown!.RunOrigin}. This says nothing about how it is now." : "No"),
            ]);
        })));
    }

    private async Task FixAsync(CheckItem i)
    {
        try { if (await CheckRows.FixAsync(_main, [i], _shown) && ScanRunner.Last?.Playbook is { } v && v.PlaybookId == _shown?.PlaybookId) Build(v); }
        catch (Exception ex) { Log.Error("Playbook fix", ex); Dialog.Show(_main, "The change couldn't be made", ex.Message, DialogKind.Error); }
    }
}
