using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.App.Pages;

public sealed class SettingsPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _updateBox = new() { Margin = new Thickness(16, 12, 16, 14) };
    private readonly ProgressBar _progress = new() { Margin = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed, Maximum = 1 };

    public SettingsPage(MainWindow main)
    {
        _main = main;
        var (root, body, _) = Layout.Page("Settings", "");
        Content = root;
        var s = AppSettings.Current;

        body.Children.Add(Layout.Section("Updates", 0));
        body.Children.Add(Layout.Panel(_updateBox));
        RenderUpdate(main.AvailableUpdate, null);

        body.Children.Add(Layout.Section("General", 22));
        var general = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        general.Children.Add(Check("Check for Amethyst Toolkit updates when the app opens", s.CheckForUpdatesOnLaunch, v => s.CheckForUpdatesOnLaunch = v,
            "One request to GitHub at launch. Nothing runs in the background."));
        general.Children.Add(Check("Check imported playbooks for updates when the app opens", s.CheckPlaybookUpdatesOnLaunch, v => s.CheckPlaybookUpdatesOnLaunch = v,
            "Uses each playbook's own GitHub source. Updates are only downloaded when you choose to."));
        general.Children.Add(Check("Create a System Restore point before risky changes", s.CreateRestorePoints, v => s.CreateRestorePoints = v,
            "Applies to moderate and advanced tweaks, admin-level changes, NVIDIA profiles and playbooks. Amethyst also keeps its own backups either way."));
        body.Children.Add(Layout.Panel(general));

        body.Children.Add(Layout.Section("Data", 22));
        var data = new StackPanel { Margin = new Thickness(16, 12, 16, 12) };
        data.Children.Add(Layout.Muted($"Settings, backups, imported profiles and logs are stored in {AppPaths.DataRoot}. Updates never touch this folder."));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
        buttons.Children.Add(Layout.Button("Open data folder", "Secondary", (_, _) => Native.OpenFolder(AppPaths.DataRoot)));
        buttons.Children.Add(Layout.Button("Open logs", "Secondary", (_, _) => Native.OpenFolder(App.LogFolder)));
        data.Children.Add(buttons);
        body.Children.Add(Layout.Panel(data));

        body.Children.Add(Layout.Section("About", 22));
        var about = new StackPanel();
        about.Children.Add(Layout.Row("Version", AppInfo.Version + (AppPaths.IsPortable ? " (portable)" : AppPaths.IsInstalled ? " (installed)" : "")));
        about.Children.Add(Layout.Row("License", "MIT. Free and open source."));
        about.Children.Add(Layout.Row("Source", "github.com/" + AppInfo.Repository));
        about.Children.Add(Layout.Row("Privacy", "No telemetry, accounts or tracking. Network access only for update checks you can turn off.", last: true));
        body.Children.Add(Layout.Panel(about));
        var links = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(-8, 10, 0, 0) };
        links.Children.Add(Layout.Button("GitHub", "Ghost", (_, _) => Native.Open("https://github.com/" + AppInfo.Repository)));
        links.Children.Add(Layout.Button("amethystoc.net", "Ghost", (_, _) => Native.Open(AppInfo.Website)));
        links.Children.Add(Layout.Button("Third-party notices", "Ghost", (_, _) => Dialog.Show(_main, "Third-party software",
            "Amethyst Toolkit uses SharpCompress (MIT), YamlDotNet (MIT) and Microsoft .NET libraries (MIT). NVIDIA driver settings are written through NVIDIA's NVAPI, the same interface NVIDIA Profile Inspector (MIT) uses. .apbx support follows the published AME Wizard playbook format.")));
        body.Children.Add(links);
    }

    private static CheckBox Check(string label, bool value, Action<bool> set, string help)
    {
        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Get("Text") });
        content.Children.Add(new TextBlock { Text = help, Foreground = Brushes2.Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        var cb = new CheckBox { IsChecked = value, Content = content, Margin = new Thickness(0, 4, 0, 8) };
        cb.Click += (_, _) => { set(cb.IsChecked == true); AppSettings.Current.Save(); };
        return cb;
    }

    private void RenderUpdate(AppUpdate? update, string? error)
    {
        _updateBox.Children.Clear();
        var head = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(actions);
        var text = new StackPanel();
        head.Children.Add(text);
        _updateBox.Children.Add(head);

        text.Children.Add(new TextBlock { Text = $"Installed: {AppInfo.Version}", Foreground = Brushes2.Get("Text.Strong") });
        if (error != null)
            text.Children.Add(new TextBlock { Text = error, Foreground = Brushes2.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
        else if (update == null)
            text.Children.Add(Layout.Muted(AppSettings.Current.LastUpdateError is { } err ? "Last check failed: " + err : AppSettings.Current.LastUpdateCheck is { } t ? $"You have the latest version (checked {t:g})." : "Not checked yet."));
        else
        {
            text.Children.Add(new TextBlock { Text = $"Available: {update.Version}{(update.Published is { } p ? $" (released {p:d})" : "")}", Foreground = Brushes2.Accent, Margin = new Thickness(0, 3, 0, 0) });
            actions.Children.Add(Layout.Button("Skip this version", "Ghost", (_, _) =>
            {
                AppSettings.Current.SkippedVersion = update.Version; AppSettings.Current.Save();
                Dialog.Show(_main, "Skipped", $"You won't be reminded about {update.Version} at launch. You can still install it here.");
            }));
            actions.Children.Add(Layout.Button("Download and install", "Primary", async (s, _) => await InstallAsync(update, (Button)s)));
        }
        actions.Children.Insert(0, Layout.Button("Check now", "Secondary", async (s, _) => await CheckAsync((Button)s)));
        if (update != null && !string.IsNullOrWhiteSpace(update.Notes))
        {
            _updateBox.Children.Add(new TextBlock { Text = "Release notes", Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(0, 14, 0, 4) });
            _updateBox.Children.Add(new Border
            {
                Background = Brushes2.Get("Bg.Input"), CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8),
                Child = new ScrollViewer { MaxHeight = 220, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = new TextBlock { Text = update.Notes.Trim(), TextWrapping = TextWrapping.Wrap, FontSize = 12 } },
            });
            _updateBox.Children.Add(new Button { Content = "View release on GitHub", Style = (Style)FindResource("Link"), Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });
            ((Button)_updateBox.Children[^1]).Click += (_, _) => Native.Open(update.ReleaseUrl);
        }
        _updateBox.Children.Add(Layout.Muted("Updates come only from GitHub Releases and are checked against the release's SHA-256 checksums before anything runs.", 11.5));
        ((FrameworkElement)_updateBox.Children[^1]).Margin = new Thickness(0, 12, 0, 0);
        _updateBox.Children.Add(_progress);
    }

    private async Task CheckAsync(Button button)
    {
        button.IsEnabled = false;
        try { RenderUpdate(await _main.CheckForAppUpdateAsync(quiet: false), null); }
        catch (Exception ex) { RenderUpdate(null, ex.Message); }
        finally { button.IsEnabled = true; }
    }

    private async Task InstallAsync(AppUpdate update, Button button)
    {
        if (!Dialog.Confirm(_main, $"Install Amethyst Toolkit {update.Version}?",
                update.IsInstaller
                    ? "The installer will run silently and reopen the app. Your settings and imported profiles are kept."
                    : "The app will close, replace its files and reopen. Your settings and imported profiles are kept.", "Install")) return;
        button.IsEnabled = false;
        _progress.Visibility = Visibility.Visible;
        try
        {
            var file = await AppUpdater.DownloadAsync(update, new Progress<double>(p => _progress.Value = p));
            OperationHistory.Add("Updates", $"Downloaded and verified {update.Version}", OperationOutcome.Success);
            AppUpdater.Install(update, file);
            Application.Current.Shutdown();
        }
        catch (Exception ex)
        {
            Log.Error("Update failed", ex);
            OperationHistory.Add("Updates", $"Update to {update.Version}", OperationOutcome.Failed, ex.Message);
            Dialog.Show(_main, "Update not installed", ex.Message, DialogKind.Error);
            button.IsEnabled = true;
            _progress.Visibility = Visibility.Collapsed;
        }
    }
}
