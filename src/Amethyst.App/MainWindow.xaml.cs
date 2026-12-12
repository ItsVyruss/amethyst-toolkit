using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Amethyst.App.Pages;
using Amethyst.App.Search;
using Amethyst.Core;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Search;
using Amethyst.Core.Tweaks;
using Amethyst.Core.Updates;

namespace Amethyst.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, Func<UserControl>> _pages = new();
    private readonly Dictionary<string, RadioButton> _nav = new();
    private readonly List<(string Key, string Title, string Description)> _pageInfo = new();
    private readonly List<TextBlock> _navHeaders = new();
    public AppUpdate? AvailableUpdate { get; private set; }

    private const double SidebarWide = 216, SidebarNarrow = 56;

    /// <summary>One-shot: restarted by each page change, stopped once it fires. Never runs while idle.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _trim =
        new(System.Windows.Threading.DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromSeconds(4) };

    private SearchPanel? _searchPanel;
    /// <summary>Built when search first opens and dropped on the next page change, so it never goes stale and
    /// doesn't hold memory while search isn't being used.</summary>
    private SearchIndex? _searchIndex;
    private Task? _searchBuild;

    public MainWindow()
    {
        InitializeComponent();
        FitToScreen();
        SourceInitialized += (_, _) => Native.DarkTitleBar(this);
        VersionText.Text = $"v{AppInfo.Version}{(AppPaths.IsPortable ? "  portable" : "")}";
        var t = System.Diagnostics.Stopwatch.StartNew();
        BuildNavigation();
        var navMs = t.ElapsedMilliseconds;
        SetCollapsed(AppSettings.Current.SidebarCollapsed, animate: false);
        SetStatus(null);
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
            RefreshNotifications();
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
        PreviewKeyDown += OnWindowKey;
    }

    /// <summary>
    /// The default size is larger than a small or highly scaled display (1366×768 at 125% leaves about 1093×614),
    /// where the window used to open partly off-screen. Shrink it to the work area, minimums allowing.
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

    // ---------- Navigation ----------

    private static readonly Dictionary<string, string> AppIcons = new() { ["brave"] = "" };

    private void BuildNavigation()
    {
        var catalog = DefinitionCatalog.Default;
        if (catalog.Problems.Count > 0) Log.Warn($"{catalog.Problems.Count} definition problem(s); see earlier log lines.");

        AddItem("dashboard", "Dashboard", "", "What's applied on this PC and what's still recommended.", () => new DashboardPage(this));

        AddHeader("OPTIMIZE");
        var windows = catalog.ByGroup("windows").Concat(catalog.ByGroup("maintenance")).ToList();
        AddItem("optimization", "Windows Optimization", "",
            "Privacy, performance, gaming, network, Explorer and update settings, and maintenance actions.",
            () => new TweaksPage(this, "Windows Optimization",
                "Every change is backed up and can be undone here. Filter by status, search, or pick a category.", windows));
        foreach (var cat in catalog.ByGroup("app"))
        {
            var c = cat;
            AddItem(c.Id, c.Title, AppIcons.GetValueOrDefault(c.Id, ""), c.Description, () => new TweaksPage(this, c));
        }
        AddItem("startup", "Startup Apps", "", "Programs that start when you sign in.", () => new StartupPage(this));
        AddItem("power", "Power Plans", "", "Power plans and processor limits.", () => new PowerPage(this));

        AddHeader("PROFILES");
        AddItem("playbooks", "Playbooks", "", "Import, apply, check and roll back AME playbooks (.apbx).", () => new PlaybooksPage(this));
        AddItem("nvidia", "GPU Profiles", "", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.", () => new NvidiaPage(this));
        AddItem("gpudebloat", "GPU Driver Debloater", "\uE90F",
            "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.", () => new GpuDebloaterPage(this));

        AddHeader("SYSTEM");
        AddItem("bios", "BIOS / SCEWIN", "", "Read, back up and change BIOS settings through AMI's SCEWIN.", () => new ScewinPage(this));
        AddItem("sysinfo", "System Information", "", "Hardware and Windows details.", () => new SystemInfoPage());
        AddItem("history", "History", "", "Everything Amethyst changed, and rollback for playbook runs.", () => new HistoryPage(this));

        _pages["settings"] = () => new SettingsPage(this);
        _nav["settings"] = SettingsNav;
        _pageInfo.Add(("settings", "Settings", "Updates, restore points, data folder and about."));
        SettingsNav.Tag = "";
        SettingsNav.Name = "settings";
    }

    private void AddHeader(string text)
    {
        var header = new TextBlock { Text = text, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(20, 16, 0, 6) };
        _navHeaders.Add(header);
        NavPanel.Children.Add(header);
    }

    private void AddItem(string key, string title, string icon, string description, Func<UserControl> factory)
    {
        var rb = new RadioButton { Content = title, Tag = icon, Style = (Style)FindResource("NavItem"), Name = key.Replace("-", "_"), ToolTip = title };
        System.Windows.Automation.AutomationProperties.SetName(rb, title);
        rb.Checked += Nav_Checked;
        _pages[key] = factory;
        _nav[key] = rb;
        _pageInfo.Add((key, title, description));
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
            _searchIndex = null; // whatever the page does next (imports, reads) may change what search should find
            ScheduleTrim();
        }
        catch (Exception ex)
        {
            Log.Error($"Opening page {key}", ex);
            Dialog.Show(this, "Could not open this page", ex.Message, DialogKind.Error);
        }
    }

    // ---------- Sidebar ----------

    private void Collapse_Click(object sender, RoutedEventArgs e)
    {
        var collapse = !AppSettings.Current.SidebarCollapsed;
        AppSettings.Current.SidebarCollapsed = collapse;
        AppSettings.Current.Save();
        SetCollapsed(collapse, animate: true);
    }

    private void SetCollapsed(bool collapsed, bool animate)
    {
        Shell.SetCompact(Sidebar, collapsed);
        BrandText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        Brand.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        CollapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        CollapseButton.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        CollapseButton.Content = collapsed ? "" : "";
        CollapseButton.ToolTip = collapsed ? "Expand sidebar" : "Collapse sidebar";
        foreach (var h in _navHeaders) h.Visibility = collapsed ? Visibility.Hidden : Visibility.Visible;
        VersionText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        var width = collapsed ? SidebarNarrow : SidebarWide;
        if (animate && Motion.Enabled)
        {
            var a = new DoubleAnimation(width, TimeSpan.FromMilliseconds(160)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            a.Completed += (_, _) => { Sidebar.BeginAnimation(WidthProperty, null); Sidebar.Width = width; };
            Sidebar.BeginAnimation(WidthProperty, a);
        }
        else
        {
            Sidebar.BeginAnimation(WidthProperty, null);
            Sidebar.Width = width;
        }
    }

    // ---------- Top bar ----------

    /// <summary>The status line in the top bar. The dashboard passes its counts once it has evaluated the tweaks.</summary>
    public void SetStatus((int Applied, int Total, int Recommended)? tweaks)
    {
        var who = Admin.IsElevated ? "Administrator" : "Standard user";
        if (tweaks is { } t)
        {
            StatusText.Text = $"{t.Applied} of {t.Total} tweaks applied  ·  {who}";
            StatusDot.Fill = t.Recommended == 0 ? Brushes2.Ok : Brushes2.Get("Accent");
            StatusPanel.ToolTip = t.Recommended == 0 ? "Every recommended tweak is applied." : $"{t.Recommended} recommended tweak(s) not applied yet. See the dashboard.";
        }
        else
        {
            StatusText.Text = $"{WindowsVersion.DisplayVersion} build {WindowsVersion.Build}  ·  {who}";
            StatusDot.Fill = Brushes2.Muted;
            StatusPanel.ToolTip = null;
        }
    }

    private void SettingsButton_Click(object sender, RoutedEventArgs e) => Navigate("settings");

    private void UpdateBadge_Click(object sender, RoutedEventArgs e) => Navigate("settings");

    private void Notify_Click(object sender, RoutedEventArgs e)
    {
        RefreshNotifications();
        NotifyPopup.IsOpen = true;
        Motion.Reveal(NotifyList, 120);
    }

    /// <summary>Things that need the user: updates and playbooks waiting for a restart. Rebuilt on demand, never polled.</summary>
    public void RefreshNotifications()
    {
        NotifyList.Children.Clear();
        var items = new List<(string Title, string Detail, Action Open)>();
        if (AvailableUpdate != null) items.Add(($"Amethyst Toolkit {AvailableUpdate.Version} is available", "Open Settings to see what's new and install it.", () => Navigate("settings")));
        try
        {
            foreach (var p in PlaybookLibrary.All())
            {
                var id = p.Id;
                if (p.Update != null) items.Add(($"{p.Title} {p.Update.Version} is available", "A newer version of this playbook was published.", () => OpenPlaybook(id)));
                var run = PlaybookExecutor.Runs(p.Id).FirstOrDefault(r => !r.RolledBack);
                if (run != null && run.Finished > PlaybookExecutor.LastBoot && run.Count(ActionOutcome.Applied) > 0)
                    items.Add(($"Restart to finish {p.Title}", $"Applied {run.Finished:g}. Some changes take effect after a restart.", () => OpenPlaybook(id)));
            }
        }
        catch (Exception ex) { Log.Warn("Notifications: " + ex.Message); }

        NotifyDot.Visibility = items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        NotifyList.Children.Add(new TextBlock { Text = "Notifications", Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(14, 0, 14, 6) });
        if (items.Count == 0)
            NotifyList.Children.Add(new TextBlock { Text = "Nothing needs your attention.", Foreground = Brushes2.Muted, Margin = new Thickness(14, 4, 14, 6) });
        foreach (var (title, detail, open) in items)
        {
            var b = new Button { Style = (Style)FindResource("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 0, 6, 0), Padding = new Thickness(8, 6, 8, 6) };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.Normal, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = detail, Foreground = Brushes2.Muted, FontWeight = FontWeights.Normal, FontSize = 11.5, TextWrapping = TextWrapping.Wrap });
            b.Content = sp;
            b.Click += (_, _) => { NotifyPopup.IsOpen = false; open(); };
            NotifyList.Children.Add(b);
        }
    }

    private void OpenPlaybook(string id)
    {
        Navigate("playbooks");
        (PageHost.Content as PlaybooksPage)?.Select(id);
    }

    // ---------- Search ----------

    private void OnWindowKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control) { OpenSearch(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchLayer.Visibility == Visibility.Visible) { CloseSearch(); e.Handled = true; }
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void SearchLayer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == SearchLayer) CloseSearch();
    }

    public void OpenSearch()
    {
        if (_searchPanel == null)
        {
            _searchPanel = new SearchPanel();
            _searchPanel.Close += CloseSearch;
            _searchPanel.Open += OpenSearchResult;
            SearchHost.Content = _searchPanel;
        }
        SearchLayer.Visibility = Visibility.Visible;
        Motion.Reveal(_searchPanel, 120);
        _searchPanel.SetIndex(_searchIndex);
        _searchPanel.Reset();
        if (_searchIndex == null && _searchBuild == null) _searchBuild = BuildSearchIndexAsync();
    }

    private async Task BuildSearchIndexAsync()
    {
        try
        {
            var pages = _pageInfo.ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var index = await Task.Run(() => new SearchIndex(SearchSources.Build(pages)));
            Log.Info($"Search: indexed {index.Count} items in {sw.ElapsedMilliseconds} ms");
            _searchIndex = index;
            _searchPanel?.SetIndex(index);
        }
        catch (Exception ex)
        {
            Log.Error("Search index", ex);
        }
        finally { _searchBuild = null; }
    }

    private void CloseSearch()
    {
        SearchLayer.Visibility = Visibility.Collapsed;
        (PageHost.Content as UIElement)?.Focus();
    }

    private void OpenSearchResult(SearchEntry e)
    {
        CloseSearch();
        var id = e.ItemId;
        switch (e.Target)
        {
            case SearchSources.Url when id != null: Native.Open(id); break;
            case SearchSources.Page when id != null: Navigate(id); break;
            case SearchSources.Settings: Navigate("settings"); break;
            case SearchSources.Playbook when id != null: OpenPlaybook(id); break;
            case SearchSources.Gpu when id != null:
                Navigate("nvidia");
                (PageHost.Content as NvidiaPage)?.Select(id);
                break;
            case SearchSources.BiosPreset when id != null:
                Navigate("bios");
                (PageHost.Content as ScewinPage)?.ShowPreset(id);
                break;
            case SearchSources.BiosSetting when id != null:
                Navigate("bios");
                (PageHost.Content as ScewinPage)?.ShowSetting(id, e.Title);
                break;
            default:
                // Tweaks: the Windows Optimization page or an app page, scrolled to the tweak with its details open.
                Navigate(e.Target);
                if (id != null) (PageHost.Content as TweaksPage)?.ShowTweak(id);
                break;
        }
    }

    // ---------- Files and startup ----------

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

    /// <summary>Event-driven checks at launch only: no timers, nothing runs in the background afterwards.</summary>
    private async Task StartupChecksAsync()
    {
        var settings = AppSettings.Current;
        if (settings.CheckForUpdatesOnLaunch) await CheckForAppUpdateAsync(quiet: true);
        if (settings.CheckPlaybookUpdatesOnLaunch)
        {
            foreach (var entry in PlaybookLibrary.All().Where(p => PlaybookSources.For(p) != null))
                await PlaybookUpdates.CheckAsync(entry);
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
            if (AvailableUpdate != null) UpdateBadgeText.Text = $"Amethyst Toolkit {AvailableUpdate.Version} is available.";
            if (PageHost.Content is DashboardPage d) d.Refresh();
            RefreshNotifications();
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
}
