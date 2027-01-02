using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.App.Pages;

/// <summary>App preferences: launch checks, restore points and the data folder. Each switch saves immediately.</summary>
public sealed class SettingsPage : UserControl
{
    public SettingsPage(MainWindow main)
    {
        var (root, body, _) = Layout.Page("Settings", "Changes save as soon as you make them.");
        Content = root;
        var s = AppSettings.Current;

        body.Children.Add(Layout.Section("General", 0));
        var general = new StackPanel();
        general.Children.Add(ChoiceRow("Open Amethyst on", "The page shown when the app starts.", s.StartPage,
            [("dashboard", "Dashboard"), ("checker", "PC Checker"), ("optimization", "Tweaks overview"), ("pending", "Pending changes"), ("library", "Favorites and collections"), ("monitor", "Resource Monitor")], v => s.StartPage = v));
        general.Children.Add(SwitchRow("Check for Amethyst Toolkit updates when the app opens", "One request to GitHub at launch. Nothing runs in the background. Amethyst never starts with Windows.",
            s.CheckForUpdatesOnLaunch, v => s.CheckForUpdatesOnLaunch = v));
        general.Children.Add(SwitchRow("Check imported playbooks for updates when the app opens", "Uses each playbook's own GitHub source. Updates are only downloaded when you choose to.",
            s.CheckPlaybookUpdatesOnLaunch, v => s.CheckPlaybookUpdatesOnLaunch = v, last: true));
        body.Children.Add(Layout.Panel(general));

        body.Children.Add(Layout.Section("Appearance and notifications"));
        var look = new StackPanel();
        look.Children.Add(ChoiceRow("Theme", "Black uses pure black surfaces, for OLED screens. Takes effect the next time Amethyst starts.", s.Theme, [("amethyst", "Amethyst"), ("black", "Black")], v => s.Theme = v));
        look.Children.Add(SwitchRow("Animations", "Amethyst's own short transitions. Turning off animation effects in Windows also turns these off.", s.Animations, v => s.Animations = v));
        look.Children.Add(SwitchRow("Show a dot on the bell", "When an update is available or a playbook is waiting for a restart. Amethyst doesn't send Windows notifications.", s.ShowNotificationDot,
            v => { s.ShowNotificationDot = v; main.RefreshNotifications(); }, last: true));
        body.Children.Add(Layout.Panel(look));

        body.Children.Add(Layout.Section("Keyboard shortcuts"));
        body.Children.Add(Layout.Facts(MainWindow.Shortcuts.Select(k => (k.Keys, k.Does)), 150));

        body.Children.Add(Layout.Section("Administrator"));
        var admin = Layout.Button("Restart as administrator", "Secondary", (_, _) => RestartElevated(main));
        admin.IsEnabled = !Admin.IsElevated;
        body.Children.Add(Layout.Panel(ActionRow(Admin.IsElevated ? "Running as administrator" : "Running as a standard user",
            Admin.IsElevated ? "Changes don't ask for permission again until you close Amethyst. Start it normally to go back." : "Windows asks for permission each time a change needs it, which is the safer way to work. Restarting as administrator asks once instead.", admin)));

        body.Children.Add(Layout.Section("Gaming Mode"));
        var gaming = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };
        var mode = new ComboBox { Width = 230, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetName(mode, "Gaming Mode");
        foreach (var (key, label) in new[] { ("auto", "While a full-screen game runs"), ("on", "Always"), ("off", "Off") })
            mode.Items.Add(new ComboBoxItem { Content = label, Tag = key, IsSelected = s.GamingMode == key });
        mode.SelectionChanged += (_, _) => { if (mode.SelectedItem is ComboBoxItem { Tag: string key }) { s.GamingMode = key; s.Save(); } };
        DockPanel.SetDock(mode, Dock.Right);
        gaming.Children.Add(mode);
        var about = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        about.Children.Add(new TextBlock { Text = "Keep Amethyst out of the way", Foreground = Brushes2.Get("Text.Strong") });
        about.Children.Add(new TextBlock
        {
            Text = "Puts off update checks until you come back to Amethyst, and doesn't install updates. Windows itself reports whether something is full screen; Amethyst never looks at, changes or attaches to a game, and doesn't claim to make games faster. \"Always\" also turns off Amethyst's animations.",
            Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left,
        });
        gaming.Children.Add(about);
        body.Children.Add(Layout.Panel(gaming));

        body.Children.Add(Layout.Section("Safety"));
        body.Children.Add(Layout.Panel(SwitchRow("Offer a System Restore point before risky changes",
            "Before playbooks, moderate and advanced tweaks and admin-level changes, you're asked whether to create one; you can skip it. Turn this off to never be asked. Amethyst keeps its own backup of every value it changes either way.",
            s.CreateRestorePoints, v => s.CreateRestorePoints = v, last: true)));

        body.Children.Add(Layout.Section("Logging and data"));
        var logging = new StackPanel();
        logging.Children.Add(SwitchRow("Detailed log", "Also write routine steps, not only warnings and errors. Helpful when reporting a problem; logs stay on this PC.", s.DetailedLog, v => { s.DetailedLog = v; Log.Detailed = v; }));
        logging.Children.Add(ChoiceRow("Keep log files", "Older ones are deleted when Amethyst starts. Backups and history are never deleted.", s.LogDays.ToString(), [("0", "Always"), ("90", "90 days"), ("30", "30 days"), ("7", "7 days")], v => s.LogDays = int.Parse(v), last: true));
        body.Children.Add(Layout.Panel(logging));
        var data = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(buttons, Dock.Right);
        buttons.Children.Add(Layout.Button("Open data folder", "Secondary", (_, _) => Native.OpenFolder(AppPaths.DataRoot), icon: "\uE838"));
        buttons.Children.Add(Layout.Button("Open logs", "Secondary", (_, _) => Native.OpenFolder(App.LogFolder), icon: "\uE9F9"));
        data.Children.Add(buttons);
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock { Text = "Settings, backups, imported profiles and logs", Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(new TextBlock { Text = AppPaths.DataRoot, Style = (Style)FindResource("Mono"), Foreground = Brushes2.Muted, Margin = new Thickness(0, 4, 0, 0) });
        text.Children.Add(Layout.Muted("Updates never touch this folder.", 12));
        data.Children.Add(text);
        var folder = Layout.Panel(data);
        folder.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(folder);
    }

    private static void RestartElevated(MainWindow main)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return; } // the prompt was declined: keep this one open
        catch (Exception ex) { Dialog.Show(main, "Amethyst couldn't restart", ex.Message, DialogKind.Error); return; }
        Application.Current.Shutdown();
    }

    /// <summary>A label and explanation with a control on the right.</summary>
    private static DockPanel ActionRow(string label, string help, FrameworkElement control)
    {
        var row = new DockPanel { Margin = new Thickness(16, 14, 16, 14) };
        control.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(control, Dock.Right);
        row.Children.Add(control);
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0), VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(new TextBlock { Text = help, Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left });
        row.Children.Add(text);
        return row;
    }

    private static Border ChoiceRow(string label, string help, string value, (string Key, string Label)[] options, Action<string> set, bool last = false)
    {
        var box = new ComboBox { Width = 230 };
        System.Windows.Automation.AutomationProperties.SetName(box, label);
        foreach (var (key, text) in options) box.Items.Add(new ComboBoxItem { Content = text, Tag = key, IsSelected = key == value });
        if (box.SelectedIndex < 0) box.SelectedIndex = 0;
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is ComboBoxItem { Tag: string key }) { set(key); AppSettings.Current.Save(); } };
        return Layout.Line(ActionRow(label, help, box), last);
    }

    /// <summary>A preference row: label and explanation on the left, a switch on the right. The whole row toggles it.</summary>
    public static Border SwitchRow(string label, string help, bool value, Action<bool> set, bool last = false)
    {
        var g = new Grid { Margin = new Thickness(16, 14, 16, 14) };
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        text.Children.Add(new TextBlock { Text = label, Foreground = Brushes2.Get("Text.Strong") });
        text.Children.Add(new TextBlock { Text = help, Foreground = Brushes2.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0), MaxWidth = 760, HorizontalAlignment = HorizontalAlignment.Left });
        g.Children.Add(text);
        var sw = new CheckBox { Style = (Style)Application.Current.Resources["Switch"], IsChecked = value, VerticalAlignment = VerticalAlignment.Center, ToolTip = value ? "On" : "Off" };
        System.Windows.Automation.AutomationProperties.SetName(sw, label);
        sw.Click += (_, _) => { set(sw.IsChecked == true); sw.ToolTip = sw.IsChecked == true ? "On" : "Off"; AppSettings.Current.Save(); };
        Grid.SetColumn(sw, 1);
        g.Children.Add(sw);
        var row = new Border { BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(0, 0, 0, last ? 0 : 1), Background = Brushes2.Get("Bg.Surface"), Child = g, Cursor = System.Windows.Input.Cursors.Hand };
        // Clicking the text flips the switch too: a bigger target than the 44 px switch alone.
        text.MouseLeftButtonUp += (_, _) => { sw.IsChecked = sw.IsChecked != true; set(sw.IsChecked == true); sw.ToolTip = sw.IsChecked == true ? "On" : "Off"; AppSettings.Current.Save(); };
        return row;
    }
}

/// <summary>App self-update from GitHub Releases: check, read the notes, download, verify and install.</summary>
public sealed class UpdatesPage : UserControl
{
    private readonly MainWindow _main;
    private readonly StackPanel _updateBox = new() { Margin = new Thickness(16, 16, 16, 16) };
    private readonly ProgressBar _progress = new() { Margin = new Thickness(0, 12, 0, 0), Visibility = Visibility.Collapsed, Maximum = 1, Height = 6 };
    private readonly TextBlock _progressText = new() { FontSize = 12, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };

    public UpdatesPage(MainWindow main)
    {
        _main = main;
        var (root, body, _) = Layout.Page("Updates", "Amethyst Toolkit updates itself from its GitHub Releases. Your settings, backups and imported profiles are kept.");
        Content = root;
        body.Children.Add(Layout.Panel(_updateBox));
        RenderUpdate(main.AvailableUpdate, null);

        body.Children.Add(Layout.Section("Automatic checks"));
        var s = AppSettings.Current;
        var launch = new StackPanel();
        launch.Children.Add(SettingsPage.SwitchRow("Check for Amethyst Toolkit updates when the app opens", "One request to GitHub at launch. Nothing runs in the background.",
            s.CheckForUpdatesOnLaunch, v => s.CheckForUpdatesOnLaunch = v));
        launch.Children.Add(SettingsPage.SwitchRow("Check imported playbooks for updates when the app opens", "Playbook updates are shown on the Playbooks page and in notifications.",
            s.CheckPlaybookUpdatesOnLaunch, v => s.CheckPlaybookUpdatesOnLaunch = v, last: true));
        body.Children.Add(Layout.Panel(launch));
        var verify = Layout.Muted("Updates come only from GitHub Releases and are checked against the release's SHA-256 checksums (and its signature, when one is published) before anything runs.", 12);
        verify.Margin = new Thickness(0, 12, 0, 0);
        body.Children.Add(verify);
    }

    private void RenderUpdate(AppUpdate? update, string? error)
    {
        _updateBox.Children.Clear();
        var head = new DockPanel();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        DockPanel.SetDock(actions, Dock.Right);
        head.Children.Add(actions);
        var upToDate = AppSettings.Current.LastUpdateCheck != null && AppSettings.Current.LastUpdateError == null;
        var icon = new TextBlock
        {
            Text = update != null ? "\uE896" : error != null ? "\uEA39" : upToDate ? "\uE73E" : "\uE946", Style = (Style)FindResource("Icon"), FontSize = 20, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top,
            Foreground = update != null ? Brushes2.Accent : error != null ? Brushes2.Bad : upToDate ? Brushes2.Ok : Brushes2.Muted,
        };
        DockPanel.SetDock(icon, Dock.Left);
        head.Children.Add(icon);
        var text = new StackPanel { Margin = new Thickness(0, 0, 24, 0) };
        head.Children.Add(text);
        _updateBox.Children.Add(head);

        if (update != null)
        {
            text.Children.Add(new TextBlock { Text = $"Amethyst Toolkit {update.Version} is available", Style = (Style)FindResource("SectionTitle") });
            text.Children.Add(Layout.Muted($"You have {AppInfo.Version}{(update.Published is { } p ? $"  ·  released {p:d}" : "")}", 12.5));
            actions.Children.Add(Layout.Button("Skip this version", "Ghost", (_, _) =>
            {
                AppSettings.Current.SkippedVersion = update.Version; AppSettings.Current.Save();
                Dialog.Show(_main, "Skipped", $"You won't be reminded about {update.Version} at launch. You can still install it here.");
            }, "Don't remind me about this version at launch"));
            actions.Children.Add(Layout.Button("Check again", "Secondary", async (s, _) => await CheckAsync((Button)s)));
            actions.Children.Add(Layout.Button("Download and install", "Primary", async (s, _) => await InstallAsync(update, (Button)s), icon: "\uE896"));
        }
        else
        {
            text.Children.Add(new TextBlock
            {
                Text = error != null ? "Couldn't check for updates" : upToDate ? "You're up to date" : "Not checked yet",
                Style = (Style)FindResource("SectionTitle"),
            });
            text.Children.Add(Layout.Muted($"Installed: {AppInfo.Version}{(AppPaths.IsPortable ? " (portable)" : AppPaths.IsInstalled ? " (installed)" : "")}", 12.5));
            if (error != null)
                text.Children.Add(new TextBlock { Text = error, Foreground = Brushes2.Bad, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            else if (AppSettings.Current.LastUpdateError is { } err)
                text.Children.Add(new TextBlock { Text = "Last check failed: " + err, Foreground = Brushes2.Warn, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            else if (AppSettings.Current.LastUpdateCheck is { } t)
                text.Children.Add(Layout.Muted($"Last checked {t:g}", 12.5));
            actions.Children.Add(Layout.Button("Check now", "Primary", async (s, _) => await CheckAsync((Button)s), icon: "\uE895"));
        }

        if (update != null && !string.IsNullOrWhiteSpace(update.Notes))
        {
            _updateBox.Children.Add(new TextBlock { Text = "WHAT'S NEW", Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(34, 18, 0, 6) });
            _updateBox.Children.Add(new Border
            {
                Background = Brushes2.Get("Bg.Input"), BorderBrush = Brushes2.Get("Border"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(34, 0, 0, 0),
                Child = new ScrollViewer { MaxHeight = 320, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = NotesView.Render(update.Notes) },
            });
            var link = new Button { Content = "View release on GitHub", Style = (Style)FindResource("Link"), Margin = new Thickness(34, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
            link.Click += (_, _) => Native.Open(update.ReleaseUrl);
            _updateBox.Children.Add(link);
        }
        _progress.Margin = new Thickness(34, 14, 0, 0);
        _progressText.Margin = new Thickness(34, 6, 0, 0);
        _progressText.Foreground = Brushes2.Muted;
        _updateBox.Children.Add(_progress);
        _updateBox.Children.Add(_progressText);
    }

    private async Task CheckAsync(Button button)
    {
        button.IsEnabled = false;
        var label = button.Content;
        button.Content = "Checking…";
        try { RenderUpdate(await _main.CheckForAppUpdateAsync(quiet: false), null); }
        catch (Exception ex) { RenderUpdate(null, ex.Message); }
        finally { button.IsEnabled = true; button.Content = label; }
    }

    private async Task InstallAsync(AppUpdate update, Button button)
    {
        if (Core.Diagnostics.QuietMode.FullScreenAppActive && AppSettings.Current.GamingMode != "off")
        {
            Dialog.Show(_main, "A full-screen app is running", "Amethyst doesn't install updates while a game or another full-screen app is running. Close it and try again.");
            return;
        }
        if (!Dialog.Confirm(_main, $"Install Amethyst Toolkit {update.Version}?",
                update.IsInstaller
                    ? "The installer will run silently and reopen the app. Your settings and imported profiles are kept."
                    : "The app will close, replace its files and reopen. Your settings and imported profiles are kept.", "Install")) return;
        button.IsEnabled = false;
        _progress.Visibility = _progressText.Visibility = Visibility.Visible;
        _progressText.Text = "Downloading…";
        try
        {
            var file = await AppUpdater.DownloadAsync(update, new Progress<double>(p => { _progress.Value = p; _progressText.Text = $"Downloading… {p:P0}"; }));
            _progressText.Text = "Verified. Installing…";
            OperationHistory.Add("Updates", $"Downloaded and verified {update.Version}", OperationOutcome.Success);
            AppUpdater.Install(update, file);
            Application.Current.Shutdown();
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            // The installer's administrator prompt was declined.
            Log.Info("Update: the installer's permission prompt was declined");
            Dialog.Show(_main, "Update cancelled", "Windows' permission prompt was declined, so nothing was installed. Choose Download and install to try again.");
            button.IsEnabled = true;
            _progress.Visibility = _progressText.Visibility = Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Log.Error("Update failed", ex);
            OperationHistory.Add("Updates", $"Update to {update.Version}", OperationOutcome.Failed, ex.Message);
            Dialog.Show(_main, "Update not installed", ex.Message, DialogKind.Error);
            button.IsEnabled = true;
            _progress.Visibility = _progressText.Visibility = Visibility.Collapsed;
        }
    }
}

/// <summary>Version, license, privacy and links.</summary>
public sealed class AboutPage : UserControl
{
    public AboutPage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("About", "A free, open-source Windows settings, maintenance and repair utility from Amethyst OC. Open it, make the changes you want, close it.");
        actions.Children.Add(Layout.Button("GitHub", "Secondary", (_, _) => Native.Open("https://github.com/" + AppInfo.Repository), icon: "\uE71B"));
        actions.Children.Add(Layout.Button("amethystoc.net", "Secondary", (_, _) => Native.Open(AppInfo.Website), icon: "\uE774"));
        Content = root;

        var about = new StackPanel();
        about.Children.Add(Layout.Row("Version", AppInfo.Version + (AppPaths.IsPortable ? " (portable)" : AppPaths.IsInstalled ? " (installed)" : "")));
        about.Children.Add(Layout.Row("License", "MIT. Free and open source."));
        about.Children.Add(Layout.Row("Source", "github.com/" + AppInfo.Repository));
        about.Children.Add(Layout.Row("Data folder", AppPaths.DataRoot));
        about.Children.Add(Layout.Row("Privacy", "No telemetry, accounts or tracking. Amethyst only goes online for update checks, which you can turn off, and for downloads and network tests you start.", last: true));
        body.Children.Add(Layout.Panel(about));

        body.Children.Add(Layout.Section("Safety"));
        var safety = new StackPanel();
        safety.Children.Add(Layout.Row("Backups", "Registry values are backed up before each change, and every tweak can be undone from the same switch."));
        safety.Children.Add(Layout.Row("Administrator rights", "Asked for only when a change needs them, through a short-lived elevated copy of the app."));
        safety.Children.Add(Layout.Row("Results", "Checked after each change. Partial results and failures are reported as such, never as success."));
        safety.Children.Add(Layout.Row("Never touched", "Windows Defender, the Firewall and security updates. Windows Update is never blocked.", last: true));
        body.Children.Add(Layout.Panel(safety));

        var notices = new Button { Content = "Third-party notices", Style = (Style)FindResource("Link"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        notices.Click += (_, _) => Dialog.Show(main, "Third-party software",
            "Amethyst Toolkit uses SharpCompress (MIT), YamlDotNet (MIT) and Microsoft .NET libraries (MIT). NVIDIA driver settings are written through NVIDIA's NVAPI, the same interface NVIDIA Profile Inspector (MIT) uses. What the G-SYNC and VRR driver settings do comes from Orbmu2k's published analysis (github.com/Orbmu2k/NvidiaGsyncTweaks); none of its code is included. .apbx support follows the published AME Wizard playbook format.");
        body.Children.Add(notices);
        body.Children.Add(Layout.Muted("Amethyst Toolkit is not affiliated with Microsoft, NVIDIA, AMD, Brave Software or Ameliorated LLC.", 12));
    }
}
