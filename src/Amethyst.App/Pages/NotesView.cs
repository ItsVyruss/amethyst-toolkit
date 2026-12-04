using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Amethyst.Core.Text;

namespace Amethyst.App.Pages;

/// <summary>Draws release notes (Markdown, parsed by <see cref="NotesMarkdown"/>) with the app's type styles.</summary>
public static class NotesView
{
    public static FrameworkElement Render(string? markdown, double fontSize = 12)
    {
        var panel = new StackPanel();
        var mono = (FontFamily)Application.Current.Resources["Font.Mono"];
        NoteBlockKind? previous = null;
        foreach (var block in NotesMarkdown.Parse(markdown))
        {
            // Lists sit tight; everything else gets paragraph spacing.
            var first = previous == null;
            var top = first ? 0 : block.Kind is NoteBlockKind.Bullet or NoteBlockKind.Numbered && previous is NoteBlockKind.Bullet or NoteBlockKind.Numbered ? 2 : 8;
            previous = block.Kind;
            switch (block.Kind)
            {
                case NoteBlockKind.Heading:
                    var h = Text(block.Spans, fontSize + (block.Level <= 2 ? 2 : 0.5));
                    h.FontWeight = FontWeights.SemiBold;
                    h.Foreground = Brushes2.Get("Text.Strong");
                    h.Margin = new Thickness(0, first ? 0 : top + 2, 0, 0);
                    panel.Children.Add(h);
                    break;
                case NoteBlockKind.Bullet:
                case NoteBlockKind.Numbered:
                    var row = new DockPanel { Margin = new Thickness(block.Level * 14, top, 0, 0) };
                    var marker = new TextBlock
                    {
                        Text = block.Kind == NoteBlockKind.Bullet ? "•" : block.Number + ".",
                        FontSize = fontSize, Foreground = Brushes2.Muted, MinWidth = block.Kind == NoteBlockKind.Bullet ? 12 : 18,
                    };
                    DockPanel.SetDock(marker, Dock.Left);
                    row.Children.Add(marker);
                    row.Children.Add(Text(block.Spans, fontSize));
                    panel.Children.Add(row);
                    break;
                case NoteBlockKind.Code:
                    panel.Children.Add(new Border
                    {
                        Background = Brushes2.Get("Bg.Hover"), CornerRadius = new CornerRadius(3), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, top, 0, 0),
                        Child = new TextBlock { Text = block.Text, FontFamily = mono, FontSize = fontSize - 0.5, TextWrapping = TextWrapping.Wrap },
                    });
                    break;
                default:
                    var p = Text(block.Spans, fontSize);
                    p.Margin = new Thickness(0, top, 0, 0);
                    panel.Children.Add(p);
                    break;
            }
        }
        return panel;
    }

    private static TextBlock Text(IEnumerable<NoteSpan> spans, double size)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size };
        var mono = (FontFamily)Application.Current.Resources["Font.Mono"];
        foreach (var s in spans)
        {
            Inline run = new Run(s.Text);
            if (s.Code) { run.FontFamily = mono; run.FontSize = size - 0.5; run.Foreground = Brushes2.Get("Text.Strong"); run.Background = Brushes2.Get("Bg.Hover"); }
            if (s.Bold) { run.FontWeight = FontWeights.SemiBold; run.Foreground = Brushes2.Get("Text.Strong"); }
            if (s.Italic) run.FontStyle = FontStyles.Italic;
            if (s.Url != null)
            {
                var url = s.Url;
                var link = new Hyperlink(run) { Foreground = Brushes2.Accent, TextDecorations = null, Cursor = System.Windows.Input.Cursors.Hand, ToolTip = url };
                link.Click += (_, _) => Native.Open(url);
                tb.Inlines.Add(link);
            }
            else tb.Inlines.Add(run);
        }
        return tb;
    }
}
