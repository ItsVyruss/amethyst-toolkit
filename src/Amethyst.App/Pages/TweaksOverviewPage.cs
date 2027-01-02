using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Tweaks;

namespace Amethyst.App.Pages;

/// <summary>The front page of Tweaks: every category with its subcategories, what is applied and what is recommended.</summary>
public sealed class TweaksOverviewPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public TweaksOverviewPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Windows Optimizer", "Every setting Amethyst offers for Windows and apps, by category. Every switch is backed up first and can be undone.");
        _body = body;
        actions.Children.Add(Layout.Button("Search settings", "Secondary", (_, _) => main.OpenSearch(), "Search by what it does or its technical name (Ctrl+K)", "\uE721"));
        actions.Children.Add(Layout.Button("Browse all tweaks", "Secondary", (_, _) => main.Navigate("tweaks")));
        Content = root;
        Render(null);
        Loaded += async (_, _) =>
        {
            try
            {
                Render(await Task.Run(() =>
                {
                    var engine = new TweakEngine();
                    return MainWindow.Entries().Where(e => e.Tweak is { Kind: TweakKind.Toggle, Retired: false }).Select(e => (e, engine.Evaluate(e.Tweak!))).ToList();
                }));
            }
            catch (Exception ex) { Log.Error("Tweaks overview", ex); _body.Children.Insert(0, Layout.Notice("The state of the tweaks couldn't be read. " + ex.Message, Tone.Bad)); }
        };
    }

    /// <param name="states">Null until the PC has been read: the categories show at once, their counts follow.</param>
    private void Render(List<(LibraryEntry Entry, TweakState State)>? states)
    {
        _body.Children.Clear();
        var entries = MainWindow.Entries().Where(e => e.Tweak is not { Retired: true }).ToList();
        var list = new StackPanel();
        // Unsorted is listed only when something is in it.
        var categories = Taxonomy.Categories.Append(Taxonomy.UnsortedNode).Where(c => entries.Any(e => e.IsIn(c.Path))).ToList();
        for (var i = 0; i < categories.Count; i++) list.Children.Add(Row(categories[i], entries, states, i == categories.Count - 1));
        _body.Children.Add(Layout.Panel(list));
        if (states != null) _main.SetPending(TweakRunner.Count(states.Select(s => (s.Entry.Tweak!, s.State))).Todo);
    }

    private Border Row(TaxonomyNode c, List<LibraryEntry> entries, List<(LibraryEntry Entry, TweakState State)>? states, bool last)
    {
        var g = new Grid { Margin = new Thickness(16, 12, 16, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(new TextBlock { Text = c.Icon, Style = (Style)FindResource("Icon"), FontSize = 16, Foreground = Brushes2.Accent, VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 0, 0) });

        var text = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        var name = new TextBlock { TextWrapping = TextWrapping.Wrap };
        name.Inlines.Add(new Run(c.Title) { Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        name.Inlines.Add(new Run("   " + c.Description) { Foreground = Brushes2.Muted, FontSize = 12.5 });
        text.Children.Add(name);
        var links = new WrapPanel { Margin = new Thickness(0, 5, 0, 0) };
        foreach (var s in c.Children.Where(s => entries.Any(e => e.IsIn(s.Path))))
        {
            var link = new Button { Style = (Style)FindResource("Link"), Content = s.Title, Margin = new Thickness(0, 0, 18, 2), ToolTip = s.Description };
            System.Windows.Automation.AutomationProperties.SetName(link, $"{c.Title}, {s.Title}");
            link.Click += (_, _) => _main.OpenCategory(s.Path);
            links.Children.Add(link);
        }
        text.Children.Add(links);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);

        var side = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        side.Children.Add(Counts(entries.Where(e => e.IsIn(c.Path)).ToList(), states?.Where(s => s.Entry.IsIn(c.Path)).ToList()));
        var open = Layout.Button("Open", "Secondary", (_, _) => _main.OpenCategory(c.Path));
        System.Windows.Automation.AutomationProperties.SetName(open, "Open " + c.Title);
        side.Children.Add(open);
        Grid.SetColumn(side, 2);
        g.Children.Add(side);
        return Layout.Line(g, last);
    }

    private static StackPanel Counts(List<LibraryEntry> entries, List<(LibraryEntry Entry, TweakState State)>? states)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0), MinWidth = 110 };
        void Add(string t, System.Windows.Media.Brush b) => sp.Children.Add(new TextBlock { Text = t, FontSize = 12, Foreground = b, HorizontalAlignment = HorizontalAlignment.Right });
        var tools = entries.Count(e => e.Tweak == null || e.Tweak.Kind != TweakKind.Toggle);
        if (states == null) Add(" ", Brushes2.Muted);
        else if (states.Count > 0)
        {
            Add($"{states.Count(s => s.State.Status == TweakStatus.Applied)} of {states.Count(s => s.State.Status != TweakStatus.Unavailable)} applied", Brushes2.Get("Text.Soft"));
            if (states.Count(s => TweakRunner.IsTodo(s.Entry.Tweak!, s.State)) is > 0 and var todo) { Add($"{todo} recommended", Brushes2.Accent); return sp; }
        }
        if (tools > 0) Add($"{tools} tool{(tools == 1 ? "" : "s")}", Brushes2.Muted);
        return sp;
    }
}
