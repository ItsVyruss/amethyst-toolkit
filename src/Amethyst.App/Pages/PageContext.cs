using System.Windows;
using System.Windows.Controls;

namespace Amethyst.App.Pages;

/// <summary>
/// Links in a page's header to related pages in other areas. Filled by the window from
/// <see cref="Amethyst.Core.Navigation.NavCatalog"/> and looked up by page title, so pages that rebuild their header
/// keep them.
/// </summary>
public static class PageContext
{
    private static readonly Dictionary<string, IReadOnlyList<(string Key, string Title)>> ByTitle = new();

    /// <summary>Opens a sidebar page by key.</summary>
    public static Action<string>? Navigate { get; set; }

    public static void Register(string title, IReadOnlyList<(string Key, string Title)> related) => ByTitle[title] = related;

    /// <summary>Adds the related links after a header's title and description.</summary>
    public static void Decorate(Panel text, string title)
    {
        if (!ByTitle.TryGetValue(title, out var related) || related.Count == 0 || Navigate == null) return;
        var links = new WrapPanel { Margin = new Thickness(0, 2, 0, 0) };
        links.Children.Add(new TextBlock { Text = "See also", Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        for (var i = 0; i < related.Count; i++)
        {
            var (key, label) = related[i];
            if (i > 0) links.Children.Add(new TextBlock { Text = "·", Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
            var link = new Button { Content = label, Style = (Style)Application.Current.FindResource("Link"), ToolTip = $"Open {label}" };
            System.Windows.Automation.AutomationProperties.SetName(link, $"Related page: {label}");
            link.Click += (_, _) => Navigate?.Invoke(key);
            links.Children.Add(link);
        }
        text.Children.Add(links);
    }
}
