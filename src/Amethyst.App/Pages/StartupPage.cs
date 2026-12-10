using System.Windows;
using System.Windows.Controls;
using Amethyst.Core.Elevation;
using Amethyst.Core.Startup;

namespace Amethyst.App.Pages;

public sealed class StartupPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _body;

    public StartupPage(MainWindow main)
    {
        _main = main;
        var (root, body, actions) = Layout.Page("Startup Apps",
            "Programs that start when you sign in. Turning one off works like Task Manager: nothing is deleted, and you can turn it back on at any time.");
        _body = body;
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync()));
        Content = root;
        Loaded += async (_, _) => await LoadAsync();
    }

    /// <summary>Reads the Run keys and startup folders off the UI thread, then builds the list.</summary>
    private async Task LoadAsync()
    {
        List<StartupEntry> entries;
        try { entries = await Task.Run(StartupManager.List); }
        catch (Exception ex) { _body.Children.Clear(); _body.Children.Add(new TextBlock { Text = ex.Message, Foreground = Brushes2.Bad }); return; }
        _body.Children.Clear();
        var list = new StackPanel();
        if (entries.Count == 0) list.Children.Add(new TextBlock { Text = "No startup entries found.", Style = (Style)FindResource("Muted"), Margin = new Thickness(16, 12, 16, 12) });
        for (var i = 0; i < entries.Count; i++) list.Children.Add(Row(entries[i], i == entries.Count - 1));
        _body.Children.Add(Layout.Panel(list));
        _body.Children.Add(Layout.Muted("Entries marked \"all users\" need administrator rights to change. Store apps manage their own startup in Settings > Apps > Startup.", 12));
        ((FrameworkElement)_body.Children[^1]).Margin = new Thickness(0, 10, 0, 0);
    }

    private Border Row(StartupEntry e, bool last)
    {
        var g = new Grid { Margin = new Thickness(16, 10, 16, 10) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var info = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
        var name = new StackPanel { Orientation = Orientation.Horizontal };
        name.Children.Add(new TextBlock { Text = e.Name, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.SemiBold });
        name.Children.Add(new TextBlock { Text = e.Source, Foreground = Brushes2.Muted, FontSize = 11.5, Margin = new Thickness(10, 1, 0, 0) });
        info.Children.Add(name);
        info.Children.Add(new TextBlock { Text = e.Command, Style = (Style)FindResource("Mono"), Foreground = Brushes2.Muted, Margin = new Thickness(0, 3, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap, ToolTip = e.Command });
        g.Children.Add(info);
        var status = new TextBlock { Text = e.Enabled ? "Enabled" : "Disabled", Foreground = e.Enabled ? Brushes2.Ok : Brushes2.Muted, FontSize = 12, Margin = new Thickness(0, 2, 16, 0) };
        Grid.SetColumn(status, 1); g.Children.Add(status);
        var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = e.Enabled, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 0, 0) };
        sw.Click += async (_, _) =>
        {
            var enable = sw.IsChecked == true;
            sw.IsEnabled = false;
            var job = new CommandJob
            {
                Title = $"{(enable ? "Enable" : "Disable")} startup: {e.Name}", Kind = "startupToggle",
                Args = { ["approvedKey"] = e.ApprovedKey, ["approvedValue"] = e.ApprovedValue, ["enabled"] = enable ? "true" : "false" },
            };
            var result = await Jobs.RunAsync(_main, job, e.RequiresAdmin, wantsRestorePoint: false);
            if (result != null && !result.AllSucceeded) Jobs.ShowResults(_main, job.Title, result);
            _ = LoadAsync();
        };
        Grid.SetColumn(sw, 2); g.Children.Add(sw);
        return new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Child = g };
    }
}
