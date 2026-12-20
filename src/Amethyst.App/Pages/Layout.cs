using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amethyst.App.Pages;

public enum Tone { Neutral, Accent, Ok, Warn, Bad }

/// <summary>
/// Builders so every code-built page shares the same header, spacing, type and controls. Spacing follows the
/// theme's 4 px grid: pages have 32 px side margins, sections are 24 px apart, panel rows have 16 px insets.
/// </summary>
public static class Layout
{
    public const double Gutter = 32, SectionGap = 24;

    private static Style S(string key) => (Style)Application.Current.Resources[key];

    /// <summary>Page frame: title and description on the left, actions on the right, scrolling body below.</summary>
    public static (DockPanel Root, StackPanel Body, StackPanel Actions) Page(string title, string description)
    {
        var root = new DockPanel();
        var header = Header(title, description, out var actions);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var body = new StackPanel { Margin = new Thickness(Gutter, 0, Gutter, Gutter) };
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body, Focusable = false });
        return (root, body, actions);
    }

    /// <summary>The page header alone, for pages that lay out their own body.</summary>
    public static DockPanel Header(string title, string description, out StackPanel actions)
    {
        var header = new DockPanel { Margin = new Thickness(Gutter, 28, Gutter, 20) };
        actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, Style = S("PageTitle") });
        if (description.Length > 0)
            text.Children.Add(new TextBlock { Text = description, Style = S("Muted"), FontSize = 13, Margin = new Thickness(0, 6, 0, 0), MaxWidth = 820, HorizontalAlignment = HorizontalAlignment.Left });
        PageContext.Decorate(text, title);
        header.Children.Add(text);
        return header;
    }

    public static TextBlock Section(string text, double top = SectionGap) => new() { Text = text, Style = S("SectionTitle"), Margin = new Thickness(0, top, 0, 10) };

    /// <summary>A section title with something on its right (a link, a count, a filter box).</summary>
    public static DockPanel Section(string text, UIElement right, double top = SectionGap)
    {
        var d = new DockPanel { Margin = new Thickness(0, top, 0, 10), LastChildFill = true };
        DockPanel.SetDock(right, Dock.Right);
        if (right is FrameworkElement fe) fe.VerticalAlignment = VerticalAlignment.Center;
        d.Children.Add(right);
        d.Children.Add(new TextBlock { Text = text, Style = S("SectionTitle"), VerticalAlignment = VerticalAlignment.Center });
        return d;
    }

    public static Border Panel(UIElement child, Thickness? padding = null) => new() { Style = S("Panel"), Padding = padding ?? new Thickness(0), Child = child };

    public static Button Button(string text, string style, RoutedEventHandler click, string? tooltip = null, string? icon = null)
    {
        var b = new Button { Style = S(style), Margin = new Thickness(8, 0, 0, 0), ToolTip = tooltip };
        if (icon == null) b.Content = text;
        else
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock { Text = icon, Style = S("Icon"), FontSize = 13, Margin = new Thickness(0, 1, 8, 0) });
            sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            b.Content = sp;
        }
        System.Windows.Automation.AutomationProperties.SetName(b, text);
        b.Click += click;
        return b;
    }

    /// <summary>A key/value row inside a panel.</summary>
    public static Border Row(string label, string value, bool last = false, Brush? valueBrush = null)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted });
        var v = new TextBlock { Text = value, Foreground = valueBrush ?? Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    public static TextBlock Muted(string text, double size = 13) => new() { Text = text, Style = S("Muted"), FontSize = size };

    public static Brush ToneBrush(Tone tone) => tone switch
    {
        Tone.Accent => Brushes2.Accent,
        Tone.Ok => Brushes2.Ok,
        Tone.Warn => Brushes2.Warn,
        Tone.Bad => Brushes2.Bad,
        _ => Brushes2.Get("Text.Soft"),
    };

    public static Brush ToneBackground(Tone tone) => Brushes2.Get(tone switch
    {
        Tone.Accent => "Accent.Bg",
        Tone.Ok => "Status.Ok.Bg",
        Tone.Warn => "Status.Warn.Bg",
        Tone.Bad => "Status.Bad.Bg",
        _ => "Neutral.Bg",
    });

    /// <summary>A status pill: coloured dot and text on a faint tint. States are always spelled out in words.</summary>
    public static Border Pill(string text, Tone tone, string? tooltip = null)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = ToneBrush(tone), Margin = new Thickness(0, 1, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, FontSize = 12, Foreground = ToneBrush(tone), VerticalAlignment = VerticalAlignment.Center });
        return new Border { Style = S("Pill"), Background = ToneBackground(tone), Child = sp, ToolTip = tooltip };
    }

    /// <summary>A notice inside a page: icon, text, optional action. For information the user should read first.</summary>
    public static Border Notice(string text, Tone tone = Tone.Neutral, UIElement? action = null)
    {
        var d = new DockPanel();
        var glyph = tone switch { Tone.Warn => "", Tone.Bad => "", Tone.Ok => "", _ => "" };
        var icon = new TextBlock { Text = glyph, Style = S("Icon"), Foreground = ToneBrush(tone == Tone.Neutral ? Tone.Accent : tone), Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        d.Children.Add(icon);
        if (action != null)
        {
            DockPanel.SetDock(action, Dock.Right);
            if (action is FrameworkElement fe) { fe.VerticalAlignment = VerticalAlignment.Center; fe.Margin = new Thickness(16, 0, 0, 0); }
            d.Children.Add(action);
        }
        d.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Brushes2.Get("Text"), VerticalAlignment = VerticalAlignment.Center });
        return new Border
        {
            Background = ToneBackground(tone == Tone.Neutral ? Tone.Accent : tone), BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6), Padding = new Thickness(16, 12, 16, 12), Child = d,
        };
    }

    /// <summary>An empty or loading state inside a panel: centred, muted, never a blank page.</summary>
    public static Border Empty(string text, string glyph = "")
    {
        var sp = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(24, 28, 24, 28) };
        sp.Children.Add(new TextBlock { Text = glyph, Style = S("Icon"), FontSize = 20, Foreground = Brushes2.Muted, HorizontalAlignment = HorizontalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, Foreground = Brushes2.Muted, TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 460, Margin = new Thickness(0, 10, 0, 0) });
        return Panel(sp);
    }

    /// <summary>
    /// Two columns side by side (left:right in stars, 24 px apart) that stack when the space is narrower than
    /// <paramref name="breakpoint"/>, so the layout holds from the 980 px minimum window to 1440p and up.
    /// </summary>
    public static Grid Columns(UIElement left, UIElement right, double leftStars = 3, double rightStars = 2, double breakpoint = 900)
    {
        var g = new Grid();
        g.Children.Add(left);
        g.Children.Add(right);
        bool? wide = null;
        void Arrange(double width)
        {
            var w = width >= breakpoint;
            if (wide == w) return;
            wide = w;
            g.ColumnDefinitions.Clear();
            g.RowDefinitions.Clear();
            if (w)
            {
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(leftStars, GridUnitType.Star) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(rightStars, GridUnitType.Star) });
                Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                Grid.SetColumn(right, 2); Grid.SetRow(right, 0);
            }
            else
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                Grid.SetColumn(left, 0); Grid.SetRow(left, 0);
                Grid.SetColumn(right, 0); Grid.SetRow(right, 1);
            }
            if (right is FrameworkElement fe) fe.Margin = new Thickness(0, w ? 0 : SectionGap, 0, 0);
        }
        Arrange(breakpoint);
        g.SizeChanged += (_, e) => { if (e.WidthChanged) Arrange(e.NewSize.Width); };
        return g;
    }

    /// <summary>A search field with a magnifier and placeholder. The box is returned for TextChanged.</summary>
    public static Grid SearchBox(string hint, out TextBox box, double width = 300)
    {
        var g = new Grid { Width = width, Height = 32 };
        box = new TextBox { Padding = new Thickness(30, 0, 8, 0), ToolTip = hint };
        System.Windows.Automation.AutomationProperties.SetName(box, hint);
        var placeholder = new TextBlock { Text = hint, Foreground = Brushes2.Muted, Margin = new Thickness(31, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false, TextTrimming = TextTrimming.CharacterEllipsis };
        var t = box;
        box.TextChanged += (_, _) => placeholder.Visibility = t.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        g.Children.Add(box);
        g.Children.Add(new TextBlock { Text = "", Style = S("Icon"), FontSize = 12, Foreground = Brushes2.Muted, Margin = new Thickness(11, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false });
        g.Children.Add(placeholder);
        return g;
    }
}
