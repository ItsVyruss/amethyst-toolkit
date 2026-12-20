using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Amethyst.App.Pages;
using Amethyst.App.Pages.Network;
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

    private const double SidebarWide = 232, SidebarNarrow = 60;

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
        // A playbook shipped with this copy goes into the library in the background (first start only).
        _ = BundledPlaybooks.Ready;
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
        // Show the "no drop" cursor for anything Amethyst can't open, instead of accepting it and doing nothing.
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(CanOpen) ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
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

    private static readonly Dictionary<string, string> AppIcons = new() { ["brave"] = "\uE774" };

    /// <summary>Windows categories, maintenance and the app modules whose app is installed: everything the
    /// Tweaks, Pending changes and Applied views cover, and what the dashboard counts.</summary>
    public static List<TweakCategory> TweakCategories()
    {
        var catalog = DefinitionCatalog.Default;
        return catalog.ByGroup("windows").Concat(catalog.ByGroup("maintenance"))
            .Concat(catalog.ByGroup("app").Where(c => c.App == null || c.App.DetectPaths.Select(Environment.ExpandEnvironmentVariables).Any(System.IO.File.Exists)))
            .ToList();
    }

    private void BuildNavigation()
    {
        var catalog = DefinitionCatalog.Default;
        if (catalog.Problems.Count > 0) Log.Warn($"{catalog.Problems.Count} definition problem(s); see earlier log lines.");

        AddHeader("OVERVIEW");
        AddItem("dashboard", "Dashboard", "\uE80F", "What's applied on this PC and what still needs attention.", () => new DashboardPage(this));
        AddItem("sysinfo", "System Information", "\uE7F8", "Hardware and Windows details.", () => new SystemInfoPage());

        AddHeader("OPTIMIZATION");
        AddItem("optimization", "Tweaks", "\uE9F5",
            "Privacy, performance, gaming, network, Explorer and update settings, maintenance actions and app settings.",
            () => new TweaksPage(this, "Tweaks",
                "Every change is backed up and can be undone here. Switch tweaks on or off, then apply them together.", TweakCategories()));
        AddItem("pending", "Pending Changes", "\uE823", "Recommended tweaks that aren't applied on this PC yet, and tweaks that need attention.",
            () => new TweaksPage(this, "Pending Changes",
                "Recommended changes that aren't in place on this PC yet, and anything only partly applied. Select them all or pick individually, then apply.", TweakCategories(), "todo"));
        AddItem("applied", "Applied Tweaks", "\uE73E", "Tweaks currently in place on this PC.",
            () => new TweaksPage(this, "Applied Tweaks",
                "Tweaks currently in place on this PC, read from the registry. Switch one off and apply to restore its original values.", TweakCategories(), "applied"));
        AddItem("startup", "Startup Apps", "\uE7E8", "Programs that start when you sign in.", () => new StartupPage(this));
        AddItem("power", "Power Plans", "\uE945", "Power plans and processor limits.", () => new PowerPage(this));
        AddItem("history", "History & Rollback", "\uE81C", "Everything Amethyst changed, and rollback for playbook runs.", () => new HistoryPage(this));

        AddHeader("NETWORK OPTIMIZATION");
        AddItem("netdiag", "Network Diagnostics", "\uE9D9", "Interfaces, drivers, addresses and DNS at a glance; tests that find whether a problem is the adapter, router, DNS or ISP.", () => new NetDiagnosticsPage(this));
        AddItem("netprofiles", "Network Profiles", "\uE9E9", "Balanced, Low Latency, Maximum Throughput, Maximum Stability and Custom, previewed against this PC.", () => new NetProfilesPage(this));
        AddItem("netadapter", "Network Adapter", "\uE968", "RSS, RSC, interrupt moderation, offloads, buffers and power management for wired and wireless adapters.", () => new NetSettingsPage(this, NetPageScope.Adapter));
        AddItem("nettcp", "TCP/IP", "\uE774", "Auto-tuning, ECN, congestion control, RSS/RSC, MTU, IPv4/IPv6 and network profile.", () => new NetTcpPage(this));
        AddItem("netdns", "DNS", "\uE721", "DNS servers per adapter, presets, tests and resolver comparison.", () => new NetDnsPage(this));
        AddItem("netlatency", "Latency and Responsiveness", "\uEC4A", "Measure latency, jitter, packet loss and latency under load (bufferbloat).", () => new NetLatencyPage(this));
        AddItem("netstability", "Network Stability", "\uE930", "Power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.", () => new NetStabilityPage(this));
        AddItem("netwifi", "Wi-Fi", "\uE701", "Signal, channel, band and supported standards; Wi-Fi-only adapter settings and wireless power saving.", () => new NetSettingsPage(this, NetPageScope.WiFi));
        AddItem("netethernet", "Ethernet", "\uE839", "Speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet for wired adapters.", () => new NetSettingsPage(this, NetPageScope.Ethernet));
        AddItem("netadvanced", "Advanced Network Settings", "\uE943", "Every advanced property your network drivers expose.", () => new NetSettingsPage(this, NetPageScope.Advanced));
        AddItem("netrecovery", "Reset and Recovery", "\uE777", "Network change history with undo, full restore, backup export and recovery commands.", () => new NetRecoveryPage(this));

        AddHeader("TOOLS");
        AddItem("playbooks", "Debloat Playbooks", "\uE8F1", "Import, apply, check and roll back AME Windows debloat playbooks (.apbx).", () => new PlaybooksPage(this));
        AddItem("nvidia", "NVIDIA Inspector", "\uE7F4", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.", () => new NvidiaPage(this));
        AddItem("gpudebloat", "GPU Driver Debloat", "\uE90F",
            "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.", () => new GpuDebloaterPage(this));
        AddItem("bios", "BIOS / SCEWIN", "\uE950", "Read, back up and change BIOS settings through AMI's SCEWIN.", () => new ScewinPage(this));
        foreach (var cat in catalog.ByGroup("app"))
        {
            var c = cat;
            AddItem(c.Id, c.Title, AppIcons.GetValueOrDefault(c.Id, "\uE71D"), c.Description, () => new TweaksPage(this, c));
        }

        AddItem("settings", "Settings", "\uE713", "Launch checks, restore points and the data folder.", () => new SettingsPage(this), NavBottom);
        AddItem("updates", "Updates", "\uE895", "Check for and install Amethyst Toolkit updates from GitHub.", () => new UpdatesPage(this), NavBottom);
        AddItem("about", "About", "\uE946", "Version, license, privacy and links.", () => new AboutPage(this), NavBottom);
    }

    private void AddHeader(string text)
    {
        var header = new TextBlock { Text = text, Tag = text, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(22, _navHeaders.Count == 0 ? 4 : 18, 0, 6) };
        _navHeaders.Add(header);
        NavPanel.Children.Add(header);
    }

    private void AddItem(string key, string title, string icon, string description, Func<UserControl> factory, Panel? into = null)
    {
        var rb = new RadioButton { Content = title, Tag = icon, Style = (Style)FindResource("NavItem"), Name = key.Replace("-", "_"), ToolTip = description.Length > 0 ? $"{title}\n{description}" : title };
        ToolTipService.SetInitialShowDelay(rb, 600);
        System.Windows.Automation.AutomationProperties.SetName(rb, title);
        rb.Checked += Nav_Checked;
        _pages[key] = factory;
        _nav[key] = rb;
        _pageInfo.Add((key, title, description));
        (into ?? NavPanel).Children.Add(rb);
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
        CollapseButton.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 11, 0);
        CollapseButton.Content = collapsed ? "" : "";
        CollapseButton.ToolTip = collapsed ? "Expand sidebar" : "Collapse sidebar";
        // Collapsed: group labels give way to a thin divider so the groups stay visible.
        foreach (var h in _navHeaders)
        {
            h.Text = collapsed ? "" : (string)h.Tag;
            h.Height = collapsed ? 1 : double.NaN;
            h.Background = collapsed ? Brushes2.Get("Border") : null;
            h.Margin = collapsed ? new Thickness(18, h == _navHeaders[0] ? 4 : 12, 18, 11) : new Thickness(22, h == _navHeaders[0] ? 4 : 18, 0, 6);
        }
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

    /// <summary>
    /// The status pill in the top bar and the Pending Changes count in the sidebar. Called with counts whenever a
    /// page has just read every tweak (the dashboard, the tweak views), so there is nothing to poll.
    /// </summary>
    public void SetStatus((int Applied, int Total, int Recommended)? tweaks)
    {
        var who = Admin.IsElevated ? "Administrator" : "Standard user";
        if (tweaks is { } t)
        {
            StatusText.Text = t.Recommended == 0 ? $"Optimized  ·  {who}" : $"{t.Recommended} change{(t.Recommended == 1 ? "" : "s")} pending  ·  {who}";
            StatusDot.Fill = t.Recommended == 0 ? Brushes2.Ok : Brushes2.Get("Accent");
            StatusPanel.ToolTip = (t.Recommended == 0 ? "Every recommended tweak is applied." : $"{t.Recommended} recommended tweak(s) are not applied yet. Open Pending Changes to review them.")
                                  + $"\n{t.Applied} of {t.Total} tweaks applied.\nAmethyst is running as {who.ToLowerInvariant()}; administrator rights are asked for only when a change needs them.";
            Shell.SetBadge(_nav["pending"], t.Recommended > 0 ? t.Recommended.ToString() : null);
        }
        else
        {
            StatusText.Text = $"{WindowsVersion.DisplayVersion} build {WindowsVersion.Build}  ·  {who}";
            StatusDot.Fill = Brushes2.Muted;
            StatusPanel.ToolTip = "Amethyst is running as " + who.ToLowerInvariant() + "; administrator rights are asked for only when a change needs them.";
        }
    }

    private void UpdateBadge_Click(object sender, RoutedEventArgs e) => Navigate("updates");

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
        if (AvailableUpdate != null) items.Add(($"Amethyst Toolkit {AvailableUpdate.Version} is available", "Open Updates to see what's new and install it.", () => Navigate("updates")));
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
        NotifyList.Children.Add(new TextBlock { Text = "Notifications", Style = (Style)FindResource("SectionTitle"), Margin = new Thickness(16, 2, 16, 8) });
        if (items.Count == 0)
            NotifyList.Children.Add(new TextBlock { Text = "Nothing needs your attention.", Foreground = Brushes2.Muted, Margin = new Thickness(16, 2, 16, 6) });
        foreach (var (title, detail, open) in items)
        {
            var b = new Button { Style = (Style)FindResource("Ghost"), HorizontalContentAlignment = HorizontalAlignment.Left, Margin = new Thickness(6, 0, 6, 2), Padding = new Thickness(10, 8, 10, 8), HorizontalAlignment = HorizontalAlignment.Stretch };
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = title, Foreground = Brushes2.Get("Text.Strong"), FontWeight = FontWeights.Normal, TextWrapping = TextWrapping.Wrap });
            sp.Children.Add(new TextBlock { Text = detail, Foreground = Brushes2.Muted, FontWeight = FontWeights.Normal, FontSize = 12, Margin = new Thickness(0, 2, 0, 0), TextWrapping = TextWrapping.Wrap });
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
    private bool CanOpen(string file) =>
        file.EndsWith(".nip", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".apbx", StringComparison.OrdinalIgnoreCase)
        || PageHost.Content is ScewinPage && (file.EndsWith(".txt", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".json", StringComparison.OrdinalIgnoreCase));

    public void OpenFiles(string[] files)
    {
        if (!files.Any(CanOpen))
        {
            Dialog.Show(this, "Nothing to import", "Drop .apbx playbooks or NVIDIA Profile Inspector .nip files onto Amethyst. BIOS setting files (.txt, .json) can be dropped on the BIOS / SCEWIN page.",
                DialogKind.Info, files.Select(f => "Skipped: " + System.IO.Path.GetFileName(f)));
            return;
        }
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
            await BundledPlaybooks.Ready;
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
            if (AvailableUpdate != null) UpdateBadgeText.Text = $"Amethyst Toolkit {AvailableUpdate.Version} is available. Your settings and backups are kept when you update.";
            Shell.SetBadge(_nav["updates"], AvailableUpdate != null ? "New" : null);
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
