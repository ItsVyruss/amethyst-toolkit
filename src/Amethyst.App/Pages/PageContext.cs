using System.Windows;
using System.Windows.Controls;

namespace Amethyst.App.Pages;

/// <summary>
/// Where a page sits in the sidebar, shown in its header: the group's name above the title and links to related
/// pages below the description. Filled by the window from <see cref="Amethyst.Core.Navigation.NavCatalog"/> when it
/// builds the sidebar, and looked up by page title, so pages that rebuild their header keep it.
/// </summary>
public static class PageContext
{
    private static readonly Dictionary<string, (string? Section, IReadOnlyList<(string Key, string Title)> Related)> ByTitle = new();

    /// <summary>Opens a sidebar page by key.</summary>
    public static Action<string>? Navigate { get; set; }

    public static void Register(string title, string? section, IReadOnlyList<(string Key, string Title)> related) => ByTitle[title] = (section, related);

    /// <summary>Adds the group label before and the related links after a header's title and description.</summary>
    public static void Decorate(Panel text, string title)
    {
        if (!ByTitle.TryGetValue(title, out var ctx)) return;
        if (ctx.Section != null)
            text.Children.Insert(0, new TextBlock { Text = ctx.Section, Style = (Style)Application.Current.FindResource("Eyebrow"), Margin = new Thickness(0, 0, 0, 6) });
        if (ctx.Related.Count == 0 || Navigate == null) return;
        var links = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        links.Children.Add(new TextBlock { Text = "Related:", Foreground = Brushes2.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        for (var i = 0; i < ctx.Related.Count; i++)
        {
            var (key, label) = ctx.Related[i];
            if (i > 0) links.Children.Add(new TextBlock { Text = "·", Foreground = Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 8, 0) });
            var link = new Button { Content = label, Style = (Style)Application.Current.FindResource("Link"), ToolTip = $"Open {label}" };
            System.Windows.Automation.AutomationProperties.SetName(link, $"Related page: {label}");
            link.Click += (_, _) => Navigate?.Invoke(key);
            links.Children.Add(link);
        }
        text.Children.Add(links);
    }
}
