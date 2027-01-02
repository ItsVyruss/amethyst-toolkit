using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.HardwareInfo;
using Amethyst.Core.Infrastructure;

namespace Amethyst.App.Pages;

/// <summary>
/// What is in this PC. Without a section it lists every component as a row that opens; with one it shows everything known
/// about that part. What isn't reported says so.
/// </summary>
public sealed class HardwarePage : UserControl
{
    private readonly MainWindow _main;
    private readonly string? _section;
    private readonly StackPanel _content = new();
    private readonly Button _refresh;
    private bool _loading;

    public HardwarePage(MainWindow main, string title, string description, string? section = null)
    {
        (_main, _section) = (main, section);
        var (root, body, actions) = Layout.Page(title, description);
        if (section == null) actions.Children.Add(Layout.Button("Copy report", "Ghost", (_, _) => { if (!_loading) ClipboardText.Copy(_main, HardwareInventory.Get().ToText()); }, "Copies everything here as text. It holds no serial numbers or addresses."));
        _refresh = Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(true), "Reads the hardware again");
        actions.Children.Add(_refresh);
        body.Children.Add(_content);
        Content = root;
        Loaded += async (_, _) => { if (_content.Children.Count == 0) await LoadAsync(false); };
    }

    private async Task LoadAsync(bool refresh)
    {
        if (_loading) return;
        _loading = true;
        _refresh.IsEnabled = false;
        if (_content.Children.Count == 0) _content.Children.Add(Layout.Muted("Reading the hardware…"));
        try
        {
            var inventory = await Task.Run(() => HardwareInventory.Get(refresh));
            _content.Children.Clear();
            if (_section == null) Overview(inventory); else Section(inventory.Section(_section));
        }
        catch (Exception ex)
        {
            Log.Error("Hardware page", ex);
            _content.Children.Clear();
            _content.Children.Add(Layout.Notice("The hardware couldn't be read: " + ex.Message, Tone.Bad));
        }
        finally { _loading = false; _refresh.IsEnabled = true; }
    }

    private void Overview(HardwareInventory inventory)
    {
        var rows = new List<(HwSection Section, HwCard? Card, bool First)>();
        foreach (var s in inventory.Sections)
        {
            // Memory modules are part of the memory row; everything else is a component of its own.
            var cards = s.Key == HardwareInventory.Memory ? s.Cards.Take(1).ToList() : s.Cards;
            if (cards.Count == 0) rows.Add((s, null, true));
            for (var i = 0; i < cards.Count; i++) rows.Add((s, cards[i], i == 0));
        }
        var list = new StackPanel();
        for (var i = 0; i < rows.Count; i++)
        {
            var (s, card, first) = rows[i];
            var last = i == rows.Count - 1;
            if (card == null) { list.Children.Add(Layout.Line(new Border { Padding = new Thickness(34, 10, 16, 10), Child = Summary(s.Title, s.Error == null ? "None found" : "Couldn't be read", s.Error ?? "") }, last)); continue; }
            var facts = s.Key == HardwareInventory.Memory ? card.Facts.Concat(s.Cards.Skip(1).Select(c => new HwFact(c.Title, c.Summary))).Concat(card.More) : card.Facts.Concat(card.More);
            list.Children.Add(Layout.Expandable(Summary(first ? s.Title : "", card.Title, card.Summary), card.Problem is { } p ? Problem(p) : null,
                () => Layout.Detail((card.Problem is { } problem ? new[] { ("Problem", problem) } : []).Concat(facts.Select(f => (f.Label, f.Text))), 170), card.Title, last));
        }
        _content.Children.Add(Layout.Panel(list));
    }

    /// <summary>Someone turning a device off is a choice, not a fault.</summary>
    private static bool Off(string problem) => problem.Contains("code 22", StringComparison.OrdinalIgnoreCase);
    private static Border Problem(string problem) => Off(problem) ? Layout.Pill("Turned off", Tone.Neutral, problem) : Layout.Pill("Needs attention", Tone.Warn, problem);

    private static Grid Summary(string label, string title, string detail)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(108) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 1, 8, 0) });
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail.Length > 0) sp.Children.Add(new TextBlock { Text = detail, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(sp, 1);
        g.Children.Add(sp);
        return g;
    }

    private void Section(HwSection s)
    {
        if (s.Error != null) { _content.Children.Add(Layout.Notice("This part couldn't be read: " + s.Error, Tone.Warn)); return; }
        if (s.Cards.Count == 0) { _content.Children.Add(Layout.Empty("Windows reports none in this PC.")); return; }
        if (s.Key == HardwareInventory.Gpu)
        {
            var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 0, 0, 14) };
            links.Children.Add(Layout.Button("Graphics drivers", "Secondary", (_, _) => _main.Navigate("drivercenter")));
            links.Children.Add(Layout.Button("NVIDIA Driver Builder", "Ghost", (_, _) => _main.Navigate("driverbuilder")));
            _content.Children.Add(links);
        }
        for (var i = 0; i < s.Cards.Count; i++)
        {
            var c = s.Cards[i];
            _content.Children.Add(c.Problem is { } p ? Layout.Section(c.Title, Problem(p), i == 0 ? 0 : Layout.SectionGap) : Layout.Section(c.Title, i == 0 ? 0 : Layout.SectionGap));
            if (c.Problem is { } text) { var n = Layout.Notice(text, Off(text) ? Tone.Neutral : Tone.Warn); n.Margin = new Thickness(0, 0, 0, 10); _content.Children.Add(n); }
            _content.Children.Add(Layout.Facts(c.Facts.Concat(c.More).Select(f => (f.Label, f.Text)), 160));
        }
    }
}
