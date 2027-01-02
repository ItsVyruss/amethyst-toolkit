using System.Windows;
using System.Windows.Controls;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Updates;

namespace Amethyst.App.Pages;

/// <summary>How Amethyst starts, checks for updates and behaves around games and risky changes. Each choice saves immediately.</summary>
public sealed class SettingsPage : UserControl
{
    public SettingsPage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("General", "Changes save as soon as you make them.");
        Content = root;
        actions.Children.Add(ResetButton(main, "General", "settings", (s, d) =>
        {
            s.StartPage = d.StartPage;
            s.CheckForUpdatesOnLaunch = d.CheckForUpdatesOnLaunch;
            s.CheckPlaybookUpdatesOnLaunch = d.CheckPlaybookUpdatesOnLaunch;
            s.GamingMode = d.GamingMode;
            s.CreateRestorePoints = d.CreateRestorePoints;
        }));
        var s = AppSettings.Current;

        body.Children.Add(Layout.Section("Starting Amethyst", 0));
        var start = new StackPanel();
        start.Children.Add(Components.ChoiceRow("Open Amethyst on", "The page shown when the app starts.", s.StartPage,
            [("dashboard", "Dashboard"), ("checker", "PC Checker"), ("optimization", "Windows Optimizer"), ("pending", "Pending changes"), ("library", "Favorites and collections"), ("monitor", "Resource Monitor")], v => s.StartPage = v));
        start.Children.Add(Components.SwitchRow("Check for Amethyst Toolkit updates when the app opens", "One request to GitHub at launch. Nothing runs in the background. Amethyst never starts with Windows.",
            s.CheckForUpdatesOnLaunch, v => s.CheckForUpdatesOnLaunch = v));
        start.Children.Add(Components.SwitchRow("Check imported playbooks for updates when the app opens", "Uses each playbook's own GitHub source. Updates are only downloaded when you choose to.",
            s.CheckPlaybookUpdatesOnLaunch, v => s.CheckPlaybookUpdatesOnLaunch = v, last: true));
        body.Children.Add(Layout.Panel(start));

        body.Children.Add(Layout.Section("Gaming Mode"));
        body.Children.Add(Layout.Panel(Components.ChoiceRow("Keep Amethyst out of the way",
            "Puts off update checks until you come back to Amethyst, and doesn't install updates. Windows itself reports whether something is full screen; Amethyst never looks at, changes or attaches to a game, and doesn't claim to make games faster. \"Always\" also turns off Amethyst's animations.",
            s.GamingMode, [("auto", "While a full-screen game runs"), ("on", "Always"), ("off", "Off")], v => s.GamingMode = v, last: true)));

        body.Children.Add(Layout.Section("Safety"));
        body.Children.Add(Layout.Panel(Components.SwitchRow("Offer a System Restore point before risky changes",
            "Before playbooks, moderate and advanced tweaks and admin-level changes, you're asked whether to create one; you can skip it. Turn this off to never be asked. Amethyst keeps its own backup of every value it changes either way.",
            s.CreateRestorePoints, v => s.CreateRestorePoints = v, last: true)));
    }

    /// <summary>Puts one settings page back to its defaults, after asking, and shows it again.</summary>
    public static Button ResetButton(MainWindow main, string title, string page, Action<AppSettings, AppSettings> reset) =>
        Layout.Button("Reset to defaults", "Secondary", (_, _) =>
        {
            if (!Dialog.Confirm(main, $"Reset the {title} settings?", "The choices on this page go back to their defaults. Other settings, backups and your tweaks stay as they are.", "Reset")) return;
            reset(AppSettings.Current, new AppSettings());
            AppSettings.Current.Save();
            main.RefreshNotifications();
            main.Navigate(page);
            main.Toast($"{title} settings are back to their defaults.");
        }, "Put the choices on this page back to how they came", "\uE7A7");
}

/// <summary>Theme, motion, the sidebar and the notification dot.</summary>
public sealed class AppearancePage : UserControl
{
    public AppearancePage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("Appearance", "Changes save as soon as you make them.");
        Content = root;
        actions.Children.Add(SettingsPage.ResetButton(main, "Appearance", "appearance", (s, d) =>
        {
            s.Theme = d.Theme;
            s.Animations = d.Animations;
            s.ShowNotificationDot = d.ShowNotificationDot;
        }));
        var s = AppSettings.Current;
        var look = new StackPanel();
        look.Children.Add(Components.ChoiceRow("Theme", "Black uses pure black surfaces, for OLED screens. Takes effect the next time Amethyst starts.", s.Theme, [("amethyst", "Amethyst"), ("black", "Black")], v => s.Theme = v));
        look.Children.Add(Components.SwitchRow("Animations", "Amethyst's own short transitions. Turning off animation effects in Windows also turns these off.", s.Animations, v => s.Animations = v));
        look.Children.Add(Components.SwitchRow("Show a dot on the bell", "When an update is available or a playbook is waiting for a restart. Amethyst doesn't send Windows notifications.", s.ShowNotificationDot,
            v => { s.ShowNotificationDot = v; main.RefreshNotifications(); }));
        look.Children.Add(Components.SettingRow("Sidebar", "Collapse it to one icon per category to give pages more room. Ctrl+B does the same from anywhere.",
            Layout.Button("Collapse or expand", "Secondary", (_, _) => main.ToggleSidebar()), last: true));
        body.Children.Add(Layout.Panel(look));
    }
}

/// <summary>Administrator mode, logging and where the data is kept.</summary>
public sealed class AdvancedPage : UserControl
{
    public AdvancedPage(MainWindow main)
    {
        var (root, body, actions) = Layout.Page("Advanced", "Administrator rights, logs and where Amethyst keeps its data.");
        Content = root;
        actions.Children.Add(SettingsPage.ResetButton(main, "Advanced", "advanced", (s, d) =>
        {
            s.DetailedLog = Log.Detailed = d.DetailedLog;
            s.LogDays = d.LogDays;
        }));
        var s = AppSettings.Current;

        body.Children.Add(Layout.Section("Administrator", 0));
        var admin = Layout.Button("Restart as administrator", "Secondary", (_, _) => RestartElevated(main));
        admin.IsEnabled = !Admin.IsElevated;
        body.Children.Add(Layout.Panel(Components.SettingRow(Admin.IsElevated ? "Running as administrator" : "Running as a standard user",
            Admin.IsElevated ? "Changes don't ask for permission again until you close Amethyst. Start it normally to go back." : "Windows asks for permission each time a change needs it, which is the safer way to work. Restarting as administrator asks once instead.", admin, last: true)));

        body.Children.Add(Layout.Section("Logging"));
        var logging = new StackPanel();
        logging.Children.Add(Components.SwitchRow("Detailed log", "Also write routine steps, not only warnings and errors. Helpful when reporting a problem; logs stay on this PC.", s.DetailedLog, v => { s.DetailedLog = v; Log.Detailed = v; }));
        logging.Children.Add(Components.ChoiceRow("Keep log files", "Older ones are deleted when Amethyst starts. Backups and history are never deleted.", s.LogDays.ToString(), [("0", "Always"), ("90", "90 days"), ("30", "30 days"), ("7", "7 days")], v => s.LogDays = int.Parse(v)));
        logging.Children.Add(Components.SettingRow("Log files", "What Amethyst did and any error it met.", Layout.Button("Open logs", "Secondary", (_, _) => Native.OpenFolder(App.LogFolder), icon: "\uE838"), last: true));
        body.Children.Add(Layout.Panel(logging));

        body.Children.Add(Layout.Section("Data"));
        body.Children.Add(Layout.Panel(Components.SettingRow("Settings, backups and imported profiles", AppPaths.DataRoot + "\nUpdates never touch this folder.",
            Layout.Button("Open data folder", "Secondary", (_, _) => Native.OpenFolder(AppPaths.DataRoot), icon: "\uE838"), last: true)));
    }

    private static void RestartElevated(MainWindow main)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" })?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223) { return; } // the prompt was declined: keep this one open
        catch (Exception ex) { Dialog.Show(main, "Amethyst couldn't restart", ex.Message, DialogKind.Error); return; }
        Application.Current.Shutdown();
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
        launch.Children.Add(Components.SwitchRow("Check for Amethyst Toolkit updates when the app opens", "One request to GitHub at launch. Nothing runs in the background.",
            s.CheckForUpdatesOnLaunch, v => s.CheckForUpdatesOnLaunch = v));
        launch.Children.Add(Components.SwitchRow("Check imported playbooks for updates when the app opens", "Playbook updates are shown on the Playbooks page and in notifications.",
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
            _updateBox.Children.Add(new TextBlock { Text = "What's new", Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(34, 18, 0, 6) });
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

        body.Children.Add(Layout.Section("Keyboard shortcuts"));
        body.Children.Add(Layout.Facts(MainWindow.Shortcuts.Select(k => (k.Keys, k.Does)), 150));

        var notices = new Button { Content = "Third-party notices", Style = (Style)FindResource("Link"), Margin = new Thickness(0, 14, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        notices.Click += (_, _) => Dialog.Show(main, "Third-party software",
            "Amethyst Toolkit uses SharpCompress (MIT), YamlDotNet (MIT) and Microsoft .NET libraries (MIT). NVIDIA driver settings are written through NVIDIA's NVAPI, the same interface NVIDIA Profile Inspector (MIT) uses. What the G-SYNC and VRR driver settings do comes from Orbmu2k's published analysis (github.com/Orbmu2k/NvidiaGsyncTweaks); none of its code is included. .apbx support follows the published AME Wizard playbook format.");
        body.Children.Add(notices);
        body.Children.Add(Layout.Muted("Amethyst Toolkit is not affiliated with Microsoft, NVIDIA, AMD, Brave Software or Ameliorated LLC.", 12));
    }
}
