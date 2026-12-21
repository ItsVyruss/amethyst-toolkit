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
        actions.Children.Add(Layout.Button("Refresh", "Secondary", async (_, _) => await LoadAsync(), "Read the startup entries again", "\uE72C"));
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
        entries = entries.OrderByDescending(e => e.Enabled).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        var on = entries.Count(e => e.Enabled);
        if (entries.Count == 0) { _body.Children.Add(Layout.Empty("No startup entries found.", "\uE7E8")); return; }
        for (var i = 0; i < entries.Count; i++) list.Children.Add(Row(entries[i], i == entries.Count - 1));
        _body.Children.Add(Layout.Section($"{on} on, {entries.Count - on} off", 0));
        _body.Children.Add(Layout.Panel(list));
        _body.Children.Add(Layout.Muted("Store apps manage their own startup in Settings > Apps > Startup.", 12));
        ((FrameworkElement)_body.Children[^1]).Margin = new Thickness(0, 12, 0, 0);
    }

    /// <summary>What a startup command runs: its file, and who made it according to the file itself.</summary>
    private static (string? File, string Publisher, string Description) Program(string command)
    {
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        var file = c.StartsWith('"') && c.IndexOf('"', 1) is > 0 and var end ? c[1..end] : exe > 0 ? c[..(exe + 4)] : c;
        if (!System.IO.File.Exists(file)) return (null, "", "");
        try
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
            return (file, v.CompanyName?.Trim() ?? "", v.FileDescription?.Trim() ?? "");
        }
        catch (Exception) { return (file, "", ""); }
    }

    private Border Row(StartupEntry e, bool last)
    {
        var (file, publisher, about) = Program(e.Command);
        var text = new StackPanel();
        text.Children.Add(new TextBlock { Text = e.Name, Foreground = e.Enabled ? Brushes2.Get("Text.Strong") : Brushes2.Get("Text.Soft"), TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock
        {
            Text = file == null && !e.Command.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? "Its program wasn't found. It may have been uninstalled." : publisher.Length > 0 ? publisher : "Publisher not stated in the file",
            Foreground = Brushes2.Muted, FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0), TextTrimming = TextTrimming.CharacterEllipsis,
        });
        var side = new StackPanel { Orientation = Orientation.Horizontal };
        side.Children.Add(new TextBlock { Text = e.Enabled ? "Starts at sign-in" : "Turned off", Width = 110, FontSize = 12.5, Foreground = e.Enabled ? Brushes2.Get("Text") : Brushes2.Muted, VerticalAlignment = VerticalAlignment.Center });
        var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = e.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "On: starts when you sign in. Off: doesn't start; nothing is deleted." };
        System.Windows.Automation.AutomationProperties.SetName(sw, e.Name);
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
        side.Children.Add(sw);
        return Layout.Expandable(text, side, () => Layout.Detail(
        [
            ("Description", about),
            ("Command", e.Command),
            ("Found in", e.Source),
            ("Turning it off", "Marks it as disabled, exactly as Task Manager does. The program and its entry stay; turn it on again here or in Task Manager."),
            ("Permission", e.RequiresAdmin ? "It starts for every user of this PC, so Windows asks for administrator permission." : ""),
        ]), e.Name, last);
    }
}
