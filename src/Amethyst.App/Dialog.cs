using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Amethyst.App;

public enum DialogKind { Info, Success, Warning, Error, Question }

/// <summary>A small dark dialog that matches the app, used instead of MessageBox.</summary>
public sealed class Dialog : Window
{
    private bool _result;
    private bool _middle;
    private TextBox? _input;

    private Dialog(Window? owner, string title, string message, DialogKind kind, IEnumerable<string>? details, string? primary, string? secondary,
        string? acknowledge = null, string? input = null, string? middle = null)
    {
        Title = title;
        Owner = owner is { IsVisible: true } ? owner : null;
        WindowStartupLocation = Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
        SizeToContent = SizeToContent.Height;
        Width = 480;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = Owner == null;
        Background = Brushes2.Get("Bg.Window");
        FontFamily = (FontFamily)Application.Current.Resources["Font.Ui"];
        FontSize = 13;
        Foreground = Brushes2.Get("Text");
        SourceInitialized += (_, _) => Native.DarkTitleBar(this);

        var (glyph, brush) = kind switch
        {
            DialogKind.Success => ("\uE73E", Brushes2.Ok),
            DialogKind.Warning => ("\uE7BA", Brushes2.Warn),
            DialogKind.Error => ("\uEA39", Brushes2.Bad),
            DialogKind.Question => ("\uE9CE", Brushes2.Accent),
            _ => ("\uE946", Brushes2.Accent),
        };

        var root = new StackPanel { Margin = new Thickness(20, 18, 20, 16) };
        var head = new DockPanel { LastChildFill = true };
        var icon = new TextBlock { Text = glyph, FontFamily = (FontFamily)Application.Current.Resources["Font.Icons"], FontSize = 16, Foreground = brush, Margin = new Thickness(0, 1, 10, 0), VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = title, Style = (Style)Application.Current.Resources["SectionTitle"] });
        if (!string.IsNullOrWhiteSpace(message))
            text.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Foreground = Brushes2.Get("Text") });
        head.Children.Add(text);
        root.Children.Add(head);

        var list = details?.Where(d => !string.IsNullOrWhiteSpace(d)).ToList();
        if (list is { Count: > 0 })
        {
            var items = new StackPanel();
            foreach (var d in list)
                items.Children.Add(new TextBlock
                {
                    Text = d, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4), FontSize = 12,
                    Foreground = d.StartsWith("Failed") ? Brushes2.Bad : Brushes2.Get("Text.Soft"),
                });
            root.Children.Add(new Border
            {
                Style = (Style)Application.Current.Resources["Panel"], Margin = new Thickness(26, 12, 0, 0), Padding = new Thickness(10, 8, 10, 4),
                Child = new ScrollViewer { MaxHeight = 260, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = items },
            });
        }

        if (input != null)
        {
            _input = new TextBox { Text = input, Margin = new Thickness(26, 12, 0, 0) };
            root.Children.Add(_input);
            Loaded += (_, _) => { _input.Focus(); _input.SelectAll(); };
        }
        CheckBox? ack = null;
        if (acknowledge != null)
        {
            ack = new CheckBox { Content = new TextBlock { Text = acknowledge, TextWrapping = TextWrapping.Wrap }, Margin = new Thickness(26, 14, 0, 0) };
            root.Children.Add(ack);
        }

        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 18, 0, 0) };
        if (secondary != null)
        {
            var cancel = new Button { Content = secondary, Style = (Style)Application.Current.Resources["Secondary"], IsCancel = true, MinWidth = 84 };
            cancel.Click += (_, _) => { _result = false; Close(); };
            buttons.Children.Add(cancel);
        }
        if (middle != null)
        {
            var alt = new Button { Content = middle, Style = (Style)Application.Current.Resources["Secondary"], MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
            alt.Click += (_, _) => { _middle = true; Close(); };
            buttons.Children.Add(alt);
        }
        var ok = new Button { Content = primary ?? "OK", Style = (Style)Application.Current.Resources["Primary"], IsDefault = true, MinWidth = 84, Margin = new Thickness(8, 0, 0, 0) };
        if (secondary == null) ok.IsCancel = true;
        ok.Click += (_, _) => { _result = true; Close(); };
        if (ack != null)
        {
            // An explicit tick is required; Enter alone can't confirm.
            ok.IsEnabled = false;
            ok.IsDefault = false;
            ack.Click += (_, _) => ok.IsEnabled = ack.IsChecked == true;
        }
        buttons.Children.Add(ok);
        root.Children.Add(buttons);
        Content = root;
        Loaded += (_, _) => Motion.Reveal(root, 120);
    }

    public static void Show(Window? owner, string title, string message, DialogKind kind = DialogKind.Info, IEnumerable<string>? details = null)
    {
        new Dialog(owner ?? Application.Current?.MainWindow, title, message, kind, details, "OK", null).ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string message, string confirm = "Continue", DialogKind kind = DialogKind.Question, IEnumerable<string>? details = null, string cancel = "Cancel",
        string? acknowledge = null)
    {
        var d = new Dialog(owner ?? Application.Current?.MainWindow, title, message, kind, details, confirm, cancel, acknowledge);
        d.ShowDialog();
        return d._result;
    }

    /// <summary>
    /// A choice between two ways forward, plus Cancel: true for <paramref name="yes"/>, false for
    /// <paramref name="no"/>, null when cancelled or closed.
    /// </summary>
    public static bool? Ask(Window? owner, string title, string message, string yes, string no, DialogKind kind = DialogKind.Question, IEnumerable<string>? details = null)
    {
        var d = new Dialog(owner ?? Application.Current?.MainWindow, title, message, kind, details, yes, "Cancel", middle: no);
        d.ShowDialog();
        return d._result ? true : d._middle ? false : null;
    }

    /// <summary>Asks for a line of text. Returns null when cancelled or left empty.</summary>
    public static string? Prompt(Window? owner, string title, string message, string initial = "", string confirm = "Save")
    {
        var d = new Dialog(owner ?? Application.Current?.MainWindow, title, message, DialogKind.Question, null, confirm, "Cancel", input: initial);
        d.ShowDialog();
        var text = d._input?.Text.Trim();
        return d._result && !string.IsNullOrEmpty(text) ? text : null;
    }
}
