using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Amethyst.Core;

namespace Amethyst.App.Pages;

/// <summary>A table column: its heading, its width, and whether it holds numbers (right-aligned).</summary>
public sealed record TableColumn(string Header, GridLength Width, bool Right = false)
{
    public static TableColumn Fixed(string header, double width, bool right = false) => new(header, new GridLength(width), right);
    public static TableColumn Fill(string header) => new(header, new GridLength(1, GridUnitType.Star));
}

/// <summary>
/// The controls pages are made of, next to the page frame in <see cref="Layout"/>: settings rows, list text, tables,
/// navigation rows and failure notices. One definition each, so a row looks and behaves the same wherever it appears.
/// </summary>
public static class Components
{
    private static Style S(string key) => (Style)Application.Current.Resources[key];

    // ---------- Settings rows ----------

    /// <summary>A name and an explanation with a control on the right.</summary>
    public static Border SettingRow(string label, string help, FrameworkElement control, bool last = false)
    {
        var row = new DockPanel { Margin = new Thickness(16, 12, 16, 12) };
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        row.Children.Add(SettingText(label, help));
        return Layout.Line(row, last);
    }

    private static StackPanel SettingText(string label, string help)
    {
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Get("Text.Strong") });
        if (help.Length > 0)
            text.Children.Add(new TextBlock { Text = help, Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left });
        return text;
    }

    /// <summary>A setting with a switch. Clicking the text flips it too. The choice is saved at once.</summary>
    public static Border SwitchRow(string label, string help, bool value, Action<bool> set, bool last = false)
    {
        var sw = Switch(label, value);
        void Changed()
        {
            set(sw.IsChecked == true);
            sw.ToolTip = sw.IsChecked == true ? "On" : "Off";
            AppSettings.Current.Save();
        }
        sw.Click += (_, _) => Changed();
        var row = SettingRow(label, help, sw, last);
        row.Background = Brushes.Transparent;
        row.Cursor = System.Windows.Input.Cursors.Hand;
        row.MouseLeftButtonUp += (_, e) =>
        {
            if (e.Handled) return;
            sw.IsChecked = sw.IsChecked != true;
            Changed();
        };
        return row;
    }

    /// <summary>A switch on its own, named for screen readers.</summary>
    public static CheckBox Switch(string name, bool value, string? tooltip = null)
    {
        var sw = new CheckBox { Style = S("Switch"), IsChecked = value, VerticalAlignment = VerticalAlignment.Center, ToolTip = tooltip ?? (value ? "On" : "Off") };
        System.Windows.Automation.AutomationProperties.SetName(sw, name);
        return sw;
    }

    /// <summary>A setting with a list of choices. The choice is saved at once.</summary>
    public static Border ChoiceRow(string label, string help, string value, (string Key, string Label)[] options, Action<string> set, bool last = false)
    {
        var box = new ComboBox { Width = 230 };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        foreach (var (key, text) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = key, IsSelected = key == value });
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string key }) { set(key); AppSettings.Current.Save(); } };
        return SettingRow(label, help, box, last);
    }

    // ---------- List text ----------

    /// <summary>The text of a list row: a name, and a quieter line under it. Long text is cut off and shown in full as a tooltip.</summary>
    public static StackPanel TwoLines(string title, string detail, bool dim = false)
    {
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get(dim ? "Text.Soft" : "Text.Strong"), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = title });
        if (detail.Length > 0)
            text.Children.Add(new TextBlock { Text = detail, Foreground = Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 1, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = detail });
        return text;
    }

    /// <summary>A row that opens something: icon, name, where it is, and a mark at the end. The whole row is the button.</summary>
    public static Button NavRow(string icon, string title, string note, Action open, bool last = false, string? tooltip = null)
    {
        var d = new DockPanel { Margin = new Thickness(14, 7, 12, 7) };
        var glyph = new TextBlock { Text = icon, Style = S("Icon"), FontSize = 13, Width = 18, TextAlignment = TextAlignment.Center, Foreground = Brushes2.Muted, Margin = new Thickness(0, 0, 10, 0) };
        DockPanel.SetDock(glyph, Dock.Left);
        d.Children.Add(glyph);
        var chevron = new TextBlock { Text = "\uE76C", Style = S("Icon"), FontSize = 8, Foreground = Brushes2.Muted, Margin = new Thickness(10, 0, 0, 0) };
        DockPanel.SetDock(chevron, Dock.Right);
        d.Children.Add(chevron);
        if (note.Length > 0)
        {
            var where = new TextBlock { Text = note, Foreground = Brushes2.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 210, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(where, Dock.Right);
            d.Children.Add(where);
        }
        d.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text"), FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis });
        var b = new Button { Style = S("RowButton"), Content = d, BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), ToolTip = tooltip };
        System.Windows.Automation.AutomationProperties.SetName(b, note.Length > 0 ? $"{title}, {note}" : title);
        b.Click += (_, _) => open();
        return b;
    }

    /// <summary>One check: a mark for how it went, what was checked, and what was found. The mark's shape says it too, not only its colour.</summary>
    public static Border StatusRow(Tone tone, string title, string detail, bool last = false, bool unknown = false)
    {
        var row = new DockPanel { Margin = new Thickness(14, 8, 16, 8) };
        var glyph = unknown ? "\uE9CE" : tone switch { Tone.Ok => "\uE73E", Tone.Warn => "\uE7BA", Tone.Bad => "\uE783", _ => "\uE946" };
        var icon = new TextBlock { Text = glyph, Style = S("Icon"), FontSize = 13, Width = 18, TextAlignment = TextAlignment.Center, Foreground = Layout.ToneBrush(tone), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 10, 0) };
        DockPanel.SetDock(icon, Dock.Left);
        row.Children.Add(icon);
        var text = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text.Soft") };
        text.Inlines.Add(new System.Windows.Documents.Run(title + "  ") { Foreground = Brushes2.Get("Text.Strong") });
        text.Inlines.Add(new System.Windows.Documents.Run(detail));
        row.Children.Add(text);
        return Layout.Line(row, last);
    }

    // ---------- Tables ----------

    /// <summary>The headings over a table's rows.</summary>
    public static Border TableHeader(IReadOnlyList<TableColumn> columns) =>
        Layout.Line(Cells(columns, columns.Select(c => (UIElement)new TextBlock { Text = c.Header, Style = S("Eyebrow") }), 8));

    /// <summary>A row of a table. Text cells come from <see cref="Cell"/>.</summary>
    public static Border TableRow(IReadOnlyList<TableColumn> columns, IEnumerable<UIElement> cells, bool last = false) => Layout.Line(Cells(columns, cells, 8), last);

    public static TextBlock Cell(string text, bool strong = false, Brush? brush = null, string? tooltip = null) => new()
    {
        Text = text, FontSize = 12.5, Foreground = brush ?? Brushes2.Get(strong ? "Text" : "Text.Muted"), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, ToolTip = tooltip,
    };

    private static Grid Cells(IReadOnlyList<TableColumn> columns, IEnumerable<UIElement> cells, double vertical)
    {
        var g = new Grid { Margin = new Thickness(16, vertical, 16, vertical) };
        foreach (var c in columns) g.ColumnDefinitions.Add(new ColumnDefinition { Width = c.Width });
        var i = 0;
        foreach (var cell in cells)
        {
            if (cell is FrameworkElement fe)
            {
                if (columns[i].Right) fe.HorizontalAlignment = HorizontalAlignment.Right;
                else if (i < columns.Count - 1) fe.Margin = new Thickness(0, 0, 12, 0);
            }
            Grid.SetColumn(cell, i++);
            g.Children.Add(cell);
        }
        return g;
    }

    // ---------- Failures ----------

    /// <summary>Says what couldn't be read and why, with a button to try again.</summary>
    public static Border Failed(string what, Exception ex, Func<Task> retry)
    {
        var again = Layout.Button("Try again", "Secondary", async (s, _) =>
        {
            ((Button)s).IsEnabled = false;
            try { await retry(); }
            finally { ((Button)s).IsEnabled = true; }
        }, icon: "\uE72C");
        return Layout.Notice($"{what} {ex.Message}", Tone.Bad, again);
    }
}
