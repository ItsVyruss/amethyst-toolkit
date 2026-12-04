using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amethyst.App.Pages;

/// <summary>Small builders so code-built pages share the same spacing and type.</summary>
public static class Layout
{
    private static Style S(string key) => (Style)Application.Current.Resources[key];

    public static (DockPanel Root, StackPanel Body, StackPanel Actions) Page(string title, string description)
    {
        var root = new DockPanel();
        var header = new DockPanel { Margin = new Thickness(28, 22, 28, 14) };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(actions, Dock.Right);
        header.Children.Add(actions);
        var text = new StackPanel { Margin = new Thickness(0, 0, 20, 0) };
        text.Children.Add(new TextBlock { Text = title, Style = S("PageTitle") });
        if (description.Length > 0) text.Children.Add(new TextBlock { Text = description, Style = S("Muted"), Margin = new Thickness(0, 4, 0, 0), MaxWidth = 720, HorizontalAlignment = HorizontalAlignment.Left });
        header.Children.Add(text);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        var body = new StackPanel { Margin = new Thickness(28, 0, 28, 24) };
        root.Children.Add(new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = body });
        return (root, body, actions);
    }

    public static TextBlock Section(string text, double top = 18) => new() { Text = text, Style = S("SectionTitle"), Margin = new Thickness(0, top, 0, 8) };

    public static Border Panel(UIElement child, Thickness? padding = null) => new() { Style = S("Panel"), Padding = padding ?? new Thickness(0), Child = child };

    public static Button Button(string text, string style, RoutedEventHandler click, string? tooltip = null)
    {
        var b = new Button { Content = text, Style = S(style), Margin = new Thickness(8, 0, 0, 0), ToolTip = tooltip };
        b.Click += click;
        return b;
    }

    /// <summary>A key/value row inside a panel.</summary>
    public static Border Row(string label, string value, bool last = false, Brush? valueBrush = null)
    {
        var g = new Grid { Margin = new Thickness(16, 9, 16, 9) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Muted });
        var v = new TextBlock { Text = value, Foreground = valueBrush ?? Brushes2.Get("Text.Strong"), TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(v, 1);
        g.Children.Add(v);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }

    public static TextBlock Muted(string text, double size = 12.5) => new() { Text = text, Style = S("Muted"), FontSize = size };
}
