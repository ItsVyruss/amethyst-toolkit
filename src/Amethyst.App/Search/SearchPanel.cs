using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Search;

namespace Amethyst.App.Search;

/// <summary>
/// The Ctrl+K search panel: a query box over a keyboard-driven result list. Up and Down move, Enter opens,
/// Escape closes. Matching parts of each title are highlighted and every result shows where it lives.
/// </summary>
public sealed class SearchPanel : Border
{
    private readonly TextBox _box = new() { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 15, Padding = new Thickness(0), MinHeight = 28, VerticalContentAlignment = VerticalAlignment.Center };
    private readonly TextBlock _placeholder = new() { Text = "Search by what it does or its name: ping, startup, RAM, VBS", IsHitTestVisible = false, FontSize = 15, VerticalAlignment = VerticalAlignment.Center };
    private readonly ListBox _list = new() { MaxHeight = 440, Margin = new Thickness(6, 0, 6, 6) };
    private readonly TextBlock _footer = new() { FontSize = 11.5, Margin = new Thickness(16, 8, 16, 10) };
    private readonly Border _divider = new() { Height = 1, Margin = new Thickness(0, 0, 0, 6) };
    /// <summary>Recent searches while the box is empty, completions while typing.</summary>
    private readonly WrapPanel _suggestions = new() { Margin = new Thickness(12, 0, 12, 6), Visibility = Visibility.Collapsed };
    private SearchIndex? _index;
    private bool _loggedFirstQuery;

    /// <summary>The pages visited last, listed while the box is empty.</summary>
    public Func<IReadOnlyList<SearchEntry>> RecentPages { get; init; } = () => [];

    public event Action<SearchEntry>? Open;
    public event Action? Close;

    public SearchPanel()
    {
        Width = 680;
        Background = Brushes2.Get("Bg.Raised");
        BorderBrush = Brushes2.Get("Border.Strong");
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(6);
        _placeholder.Foreground = Brushes2.Muted;
        _footer.Foreground = Brushes2.Muted;
        _divider.Background = Brushes2.Get("Border");
        _box.Foreground = Brushes2.Get("Text.Strong");
        _list.Style = (Style)Application.Current.Resources["SelectList"];
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
        VirtualizingPanel.SetIsVirtualizing(_list, true);

        var field = new DockPanel { Margin = new Thickness(18, 12, 16, 12) };
        var icon = new TextBlock { Text = "", Style = (Style)Application.Current.Resources["Icon"], FontSize = 14, Foreground = Brushes2.Muted, Margin = new Thickness(0, 0, 12, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        field.Children.Add(icon);
        var esc = new Border { BorderBrush = Brushes2.Get("Border.Strong"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(3), Padding = new Thickness(5, 0, 5, 1), VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Esc", Style = (Style)Application.Current.Resources["Eyebrow"], FontSize = 10 } };
        DockPanel.SetDock(esc, Dock.Right);
        field.Children.Add(esc);
        var input = new Grid();
        input.Children.Add(_placeholder);
        input.Children.Add(_box);
        field.Children.Add(input);

        var root = new StackPanel();
        root.Children.Add(field);
        root.Children.Add(_divider);
        root.Children.Add(_suggestions);
        root.Children.Add(_list);
        root.Children.Add(_footer);
        Child = root;

        _box.TextChanged += (_, _) => Run();
        _box.PreviewKeyDown += OnKey;
        _list.PreviewMouseLeftButtonUp += (_, e) =>
        {
            if (ItemsControl.ContainerFromElement(_list, (DependencyObject)e.OriginalSource) is ListBoxItem { Tag: SearchHit hit }) Pick(hit);
        };
        Run();
    }

    /// <summary>Null while the index is being built; the panel says so.</summary>
    public void SetIndex(SearchIndex? index)
    {
        _index = index;
        Run();
    }

    /// <summary>Remembers the search once it led somewhere, so half-typed words aren't kept.</summary>
    private void Pick(SearchHit hit)
    {
        UserLibrary.Current.AddSearch(_box.Text);
        Open?.Invoke(hit.Entry);
    }

    private void Suggest(string? label, IEnumerable<string> queries)
    {
        _suggestions.Children.Clear();
        var list = queries.ToList();
        _suggestions.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (list.Count == 0) return;
        if (label != null) _suggestions.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 4, 0) });
        foreach (var q in list)
        {
            var b = new Button { Style = (Style)Application.Current.Resources["Ghost"], Content = q, Padding = new Thickness(8, 3, 8, 3), MinHeight = 26, Height = 26, FontSize = 12.5 };
            System.Windows.Automation.AutomationProperties.SetName(b, "Search for " + q);
            b.Click += (_, _) => { _box.Text = q; _box.CaretIndex = q.Length; _box.Focus(); };
            _suggestions.Children.Add(b);
        }
    }

    public void Reset(string? query = null)
    {
        _box.Text = query ?? "";
        _box.CaretIndex = _box.Text.Length;
        Run();
        Dispatcher.BeginInvoke(() => { _box.Focus(); Keyboard.Focus(_box); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape:
                Close?.Invoke();
                e.Handled = true;
                break;
            case Key.Down or Key.Up when _list.Items.Count > 0:
                var i = _list.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                _list.SelectedIndex = Math.Clamp(i, 0, _list.Items.Count - 1);
                _list.ScrollIntoView(_list.SelectedItem);
                e.Handled = true;
                break;
            case Key.Enter when _list.SelectedItem is ListBoxItem { Tag: SearchHit hit }:
                Pick(hit);
                e.Handled = true;
                break;
        }
    }

    private void Run()
    {
        _placeholder.Visibility = _box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var query = _box.Text.Trim();
        if (_index == null)
        {
            _list.ItemsSource = null;
            Suggest(null, []);
            _footer.Text = "Building the search index…";
            Show(false);
            return;
        }
        if (query.Length == 0)
        {
            var pages = RecentPages();
            List(pages.Select(p => new SearchHit(p, 0, [])).ToList());
            var recent = UserLibrary.Current.Searches;
            Suggest(recent.Count > 0 ? "Recent" : "Try", recent.Count > 0 ? recent : ["ping", "startup", "RAM", "game fps", "USB", "VBS"]);
            _footer.Text = $"{_index.Count:N0} items: settings, tools, pages, imported playbooks, GPU profiles, BIOS settings and docs.";
            Show(pages.Count > 0);
            return;
        }
        var sw = Stopwatch.StartNew();
        var hits = _index.Search(query, 60, out var corrected);
        var ms = sw.Elapsed.TotalMilliseconds;
        if (!_loggedFirstQuery) { _loggedFirstQuery = true; Log.Info($"Search: first query over {_index.Count} items took {ms:0.00} ms"); }
        List(hits);
        Suggest(null, _index.Suggest(query).Where(s => !s.Equals(query, StringComparison.CurrentCultureIgnoreCase)));
        _footer.Text = hits.Count == 0 ? $"No results for \"{query}\"." : corrected != null ? $"Nothing matches \"{query}\" exactly. Showing results for \"{corrected}\"." : "↑ ↓ to move  ·  Enter to open  ·  Esc to close";
        Show(hits.Count > 0);
    }

    private void List(IReadOnlyList<SearchHit> hits)
    {
        _list.ItemsSource = hits.Select(h =>
        {
            var item = new ListBoxItem { Content = Build(h), Tag = h };
            System.Windows.Automation.AutomationProperties.SetName(item, h.Entry.Title);
            return item;
        }).ToList();
        if (hits.Count > 0) _list.SelectedIndex = 0;
    }

    private void Show(bool results)
    {
        _list.Visibility = results ? Visibility.Visible : Visibility.Collapsed;
        _divider.Visibility = Visibility.Visible;
    }

    private static UIElement Build(SearchHit hit)
    {
        var e = hit.Entry;
        var g = new Grid { Margin = new Thickness(4, 1, 4, 1) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel();
        var title = new TextBlock { Foreground = Brushes2.Get("Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis };
        var pos = 0;
        foreach (var (start, length) in hit.TitleMatches)
        {
            if (start > pos) title.Inlines.Add(new Run(e.Title[pos..start]));
            title.Inlines.Add(new Run(e.Title.Substring(start, length)) { Foreground = Brushes2.Accent, FontWeight = FontWeights.SemiBold });
            pos = start + length;
        }
        if (pos < e.Title.Length) title.Inlines.Add(new Run(e.Title[pos..]));
        text.Children.Add(title);
        if (!string.IsNullOrWhiteSpace(e.Detail))
            text.Children.Add(new TextBlock { Text = e.Detail, Foreground = Brushes2.Muted, FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 1, 0, 0) });
        g.Children.Add(text);
        var cat = new TextBlock { Text = e.Category, Style = (Style)Application.Current.Resources["Eyebrow"], Margin = new Thickness(16, 2, 0, 0), VerticalAlignment = VerticalAlignment.Top, MaxWidth = 300, TextTrimming = TextTrimming.CharacterEllipsis };
        Grid.SetColumn(cat, 1);
        g.Children.Add(cat);
        return g;
    }
}
