using System.Windows;
using System.Windows.Controls;
using Amethyst.App.Pages;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Tweaks;
using Amethyst.Core.Updates;

namespace Amethyst.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, Func<UserControl>> _pages = new();
    private readonly Dictionary<string, RadioButton> _nav = new();
    public AppUpdate? AvailableUpdate { get; private set; }

    /// <summary>One-shot: restarted by each page change, stopped once it fires. Never runs while idle.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _trim =
        new(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };

    /// <summary>
    /// The default 1180×760 is larger than a small or highly scaled display (1366×768 at 125% leaves about
    /// 1093×614), where the window used to open partly off-screen. Shrink it to the work area, minimums allowing.
    /// </summary>
    private void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
        Width = Math.Max(MinWidth, Math.Min(Width, area.Width - 24));
        Height = Math.Max(MinHeight, Math.Min(Height, area.Height - 24));
    }

    private void ScheduleTrim()
    {
        _trim.Stop();
        _trim.Start();
    }

    private static readonly Dictionary<string, string> Icons = new()
    {
        ["privacy"] = "\uE72E", ["performance"] = "\uE9D9", ["gaming"] = "\uE7FC", ["network"] = "\uE968",
        ["explorer"] = "\uEC50", ["updates"] = "\uE895", ["maintenance"] = "\uE90F", ["brave"] = "\uE774",
    };

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
        SourceInitialized += (_, _) => Native.DarkTitleBar(this);
        VersionText.Text = $"v{AppInfo.Version}{(AppPaths.IsPortable ? "  portable" : "")}";
        var t = System.Diagnostics.Stopwatch.StartNew();
        BuildNavigation();
        var navMs = t.ElapsedMilliseconds;
        ContentRendered += (_, _) =>
        {
            using var me = System.Diagnostics.Process.GetCurrentProcess();
            var sinceStart = (DateTime.Now - me.StartTime).TotalMilliseconds;
            Log.Info($"Startup: first frame {sinceStart:0} ms after launch (navigation and definitions {navMs} ms)");
            var area = SystemParameters.WorkArea;
            Log.Info($"Window {ActualWidth:0}x{ActualHeight:0} at {Left:0},{Top:0}; work area {area.Width:0}x{area.Height:0} at {area.Left:0},{area.Top:0}; DPI scale {System.Windows.Media.VisualTreeHelper.GetDpi(this).DpiScaleX:0.##}");
        };
        Loaded += async (_, _) =>
        {
            var files = App.StartupFiles;
            if (files.Length > 0) OpenFiles(files); else Navigate("dashboard");
            await StartupChecksAsync();
            ScheduleTrim();
        };
        _trim.Tick += (_, _) =>
        {
            _trim.Stop();
            // Startup and page building leave short-lived garbage behind. Collect it once the app is quiet and give
            // the freed memory back to Windows, rather than holding it until the next allocation burst. A few ms,
            // once per quiet period; nothing ticks while the app is idle.
            var before = GC.GetTotalMemory(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Log.Info($"Memory trim: managed heap {before / 1048576.0:0.0} -> {GC.GetTotalMemory(false) / 1048576.0:0.0} MB in {sw.ElapsedMilliseconds} ms");
        };
        // Files dropped anywhere go to the right page.
        Drop += (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] files) OpenFiles(files);
        };
    }

    /// <summary>Imports dropped or command-line files on the page that owns them. Importing never applies anything.</summary>
    public void OpenFiles(string[] files)
    {
        var nip = files.Where(f => f.EndsWith(".nip", StringComparison.OrdinalIgnoreCase)).ToArray();
        var apbx = files.Where(f => f.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase)).ToArray();
        if (nip.Length > 0) { Navigate("nvidia"); (PageHost.Content as NvidiaPage)?.ImportFiles(nip); }
        if (apbx.Length > 0) { Navigate("playbooks"); (PageHost.Content as PlaybooksPage)?.ImportFiles(apbx); }
        // .txt and .json are too generic to claim globally; the BIOS page takes them when it's open.
        if (PageHost.Content is ScewinPage bios)
        {
            var mine = files.Where(f => f.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)).ToArray();
            if (mine.Length > 0) bios.ImportFiles(mine);
        }
    }

    private void BuildNavigation()
    {
        var catalog = DefinitionCatalog.Default;
        if (catalog.Problems.Count > 0) Log.Warn($"{catalog.Problems.Count} definition problem(s); see earlier log lines.");

        AddItem("dashboard", "Dashboard", "\uE80F", () => new DashboardPage(this));

        AddHeader("WINDOWS");
        foreach (var cat in catalog.ByGroup("windows").Concat(catalog.ByGroup("maintenance")))
        {
            var c = cat;
            AddItem(c.Id, c.Title, Icons.GetValueOrDefault(c.Id, "\uE71D"), () => new TweaksPage(this, c));
        }

        AddHeader("APPS");
        foreach (var cat in catalog.ByGroup("app"))
        {
            var c = cat;
            AddItem(c.Id, c.Title, Icons.GetValueOrDefault(c.Id, "\uE71D"), () => new TweaksPage(this, c));
        }

        AddHeader("PROFILES");
        AddItem("nvidia", "NVIDIA Profiles", "\uE7F4", () => new NvidiaPage(this));
        AddItem("playbooks", "Playbooks (.apbx)", "\uE8F1", () => new PlaybooksPage(this));

        AddHeader("SYSTEM");
        AddItem("startup", "Startup Apps", "\uE7E8", () => new StartupPage(this));
        AddItem("power", "Power Plans", "\uE945", () => new PowerPage(this));
        AddItem("bios", "BIOS (SCEWIN)", "\uE950", () => new ScewinPage(this));
        AddItem("sysinfo", "System Info", "\uE946", () => new SystemInfoPage());

        _pages["settings"] = () => new SettingsPage(this);
        _nav["settings"] = SettingsNav;
        SettingsNav.Tag = "\uE713";
        SettingsNav.Name = "settings";
    }

    private void AddHeader(string text) =>
        NavPanel.Children.Add(new TextBlock { Text = text, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(22, 16, 0, 6) });

    private void AddItem(string key, string title, string icon, Func<UserControl> factory)
    {
        var rb = new RadioButton { Content = title, Tag = icon, Style = (Style)FindResource("NavItem"), Name = key.Replace("-", "_") };
        rb.Checked += Nav_Checked;
        _pages[key] = factory;
        _nav[key] = rb;
        NavPanel.Children.Add(rb);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        var key = _nav.FirstOrDefault(kv => kv.Value == sender).Key;
        if (key != null) Show(key);
    }

    public void Navigate(string key)
    {
        if (!_nav.TryGetValue(key, out var rb)) return;
        if (rb.IsChecked == true) Show(key); else rb.IsChecked = true;
    }

    private void Show(string key)
    {
        try
        {
            var page = _pages[key]();
            PageHost.Content = page;
            Motion.Enter(page);
            ScheduleTrim();
        }
        catch (Exception ex)
        {
            Log.Error($"Opening page {key}", ex);
            Dialog.Show(this, "Could not open this page", ex.Message, DialogKind.Error);
        }
    }

    /// <summary>Event-driven checks at launch only: no timers, nothing runs in the background afterwards.</summary>
    private async Task StartupChecksAsync()
    {
        var settings = AppSettings.Current;
        if (settings.CheckForUpdatesOnLaunch) await CheckForAppUpdateAsync(quiet: true);
        if (settings.CheckPlaybookUpdatesOnLaunch)
        {
            foreach (var entry in Amethyst.Core.Playbooks.PlaybookLibrary.All().Where(p => Amethyst.Core.Playbooks.PlaybookSources.For(p) != null))
                await Amethyst.Core.Playbooks.PlaybookUpdates.CheckAsync(entry);
            if (PageHost.Content is DashboardPage d) d.Refresh();
        }
    }

    public async Task<AppUpdate?> CheckForAppUpdateAsync(bool quiet)
    {
        try
        {
            AvailableUpdate = await AppUpdater.CheckAsync();
            AppSettings.Current.LastUpdateError = null;
            AppSettings.Current.Save();
            var skipped = AvailableUpdate != null && quiet && AppSettings.Current.SkippedVersion == AvailableUpdate.Version;
            UpdateBadge.Visibility = AvailableUpdate != null && !skipped ? Visibility.Visible : Visibility.Collapsed;
            if (AvailableUpdate != null) UpdateBadgeText.Text = $"Update to {AvailableUpdate.Version}";
            if (PageHost.Content is DashboardPage d) d.Refresh();
            return AvailableUpdate;
        }
        catch (Exception ex)
        {
            Log.Warn("Update check: " + ex.Message);
            AppSettings.Current.LastUpdateError = ex.Message;
            AppSettings.Current.Save();
            if (PageHost.Content is DashboardPage d) d.Refresh();
            if (!quiet) throw;
            return null;
        }
    }

    private void UpdateBadge_Click(object sender, RoutedEventArgs e) => Navigate("settings");
}
