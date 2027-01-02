using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using Amethyst.App.Pages;
using Amethyst.App.Pages.Benchmark;
using Amethyst.App.Pages.Network;
using Amethyst.App.Search;
using Amethyst.Core;
using Amethyst.Core.Benchmark;
using Amethyst.Core.Diagnostics;
using Amethyst.Core.HardwareInfo;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Library;
using Amethyst.Core.Navigation;
using Amethyst.Core.Playbooks;
using Amethyst.Core.Search;
using Amethyst.Core.Tweaks;
using Amethyst.Core.Updates;

namespace Amethyst.App;

public partial class MainWindow : Window
{
    private readonly Dictionary<string, Func<UserControl>> _pages = new();
    /// <summary>Areas as shown: the catalog's, with the app modules added.</summary>
    private readonly List<NavArea> _areas = new();
    private readonly Dictionary<string, RadioButton> _nav = new();
    /// <summary>The page last open in each area, so coming back returns to it.</summary>
    private readonly Dictionary<string, string> _lastPage = new();
    /// <summary>Counts and labels shown on a page's tab and on its area.</summary>
    private readonly Dictionary<string, string?> _badges = new();
    private string? _currentArea;
    public AppUpdate? AvailableUpdate { get; private set; }

    private const double SidebarWide = 224, SidebarNarrow = 52;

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
        VersionText.Text = $"{AppInfo.Version}  ·  {(Admin.IsElevated ? "Administrator" : "Standard user")}";
        VersionText.ToolTip = $"Amethyst Toolkit {AppInfo.Version}{(AppPaths.IsPortable ? " (portable)" : "")} on {WindowsVersion.DisplayVersion} build {WindowsVersion.Build}.\n"
                              + (Admin.IsElevated ? "Running as administrator." : "Administrator rights are asked for only when a change needs them.");
        // A playbook shipped with this copy goes into the library in the background (first start only).
        _ = BundledPlaybooks.Ready;
        var t = System.Diagnostics.Stopwatch.StartNew();
        BuildNavigation();
        var navMs = t.ElapsedMilliseconds;
        SetCollapsed(AppSettings.Current.SidebarCollapsed, animate: false);
        TopBar.SizeChanged += (_, e) => { if (e.WidthChanged) FitTopBar(); };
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
            if (files.Length > 0) OpenFiles(files); else Navigate(_pages.ContainsKey(AppSettings.Current.StartPage) ? AppSettings.Current.StartPage : "dashboard");
            if (QuietMode.Active) _checksDue = true; // done when you come back to Amethyst instead
            else await StartupChecksAsync();
            RefreshNotifications();
            ScheduleTrim();
        };
        _trim.Tick += (_, _) =>
        {
            _trim.Stop();
            if (ScanRunner.Running) return; // comes back when the scan ends
            // Startup and page building leave short-lived garbage behind. Collect it once the app is quiet and give
            // the freed memory back to Windows, rather than holding it until the next allocation burst. A few ms,
            // once per quiet period; nothing ticks while the app is idle.
            var before = GC.GetTotalMemory(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            Log.Info($"Memory trim: managed heap {before / 1048576.0:0.0} -> {GC.GetTotalMemory(false) / 1048576.0:0.0} MB in {sw.ElapsedMilliseconds} ms");
        };
        ScanRunner.Changed += () => { if (!ScanRunner.Running) ScheduleTrim(); };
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
        PreviewMouseDown += (_, e) =>
        {
            if (SearchLayer.Visibility == Visibility.Visible || e.ChangedButton is not (MouseButton.XButton1 or MouseButton.XButton2)) return;
            GoHistory(e.ChangedButton == MouseButton.XButton1 ? _back : _forward, e.ChangedButton == MouseButton.XButton1 ? _forward : _back);
            e.Handled = true;
        };
        _toast.Tick += (_, _) => { _toast.Stop(); ToastHost.Visibility = Visibility.Collapsed; };
        // In the background Amethyst has nothing to do; efficiency mode makes sure anything left over stays out of the way.
        Deactivated += (_, _) => QuietMode.SetEfficiency(true);
        Activated += async (_, _) =>
        {
            QuietMode.SetEfficiency(false);
            if (!_checksDue || QuietMode.Active) return;
            _checksDue = false;
            await StartupChecksAsync();
        };
    }

    /// <summary>The launch checks were put off because a full-screen game was running.</summary>
    private bool _checksDue;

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

    /// <summary>
    /// Every tweak and tool except settings of apps that aren't installed: what the lists over all categories
    /// show and the dashboard counts. An app's own page always shows its settings.
    /// </summary>
    public static List<LibraryEntry> Entries()
    {
        var missing = DefinitionCatalog.Default.ByGroup("app").Where(c => c.App != null && !c.App.DetectPaths.Select(Environment.ExpandEnvironmentVariables).Any(System.IO.File.Exists)).ToHashSet();
        return LibraryCatalog.All.Where(e => e.Tweak?.Category is not { } c || !missing.Contains(c)).ToList();
    }

    private static readonly IReadOnlyList<RailNode> AllCategories = Taxonomy.Categories.Append(Taxonomy.UnsortedNode).Select(RailNode.From).ToList();

    private TweaksPage AllList(string title, string description, string filter = "all") =>
        new(this, new ListSpec(title, description, Entries(), AllCategories) { Filter = filter, AllLabel = "All categories" });

    private TweaksPage CategoryList(TaxonomyNode c) =>
        new(this, new ListSpec(NavCatalog.Find(NavCatalog.CategoryPage(c.Path))?.Title ?? c.Title, c.Description, Entries().Where(e => e.IsIn(c.Path)).ToList(), c.Children.Select(RailNode.From).ToList()) { Root = c.Path, AllLabel = "All " + c.Title });

    private TweaksPage AppList(TweakCategory app)
    {
        var entries = app.Tweaks.Select(t => LibraryCatalog.Find(t.Id)!).ToList();
        var root = Taxonomy.Find(string.Join('/', entries[0].Path.Split('/').Take(2)))!;
        return new(this, new ListSpec(app.Title, app.Description, entries, root.Children.Select(RailNode.From).ToList()) { Root = root.Path, AllLabel = "All settings", App = app });
    }

    private HardwarePage Hardware(string key, string? section) => NavCatalog.Find(key) is { } p ? new(this, p.Title, p.Description, section) : throw new InvalidOperationException(key);

    /// <summary>What each built-in page key opens. Where a page sits, its title, icon and description come from
    /// <see cref="NavCatalog"/>.</summary>
    private Dictionary<string, Func<UserControl>> PageFactories() => new()
    {
        ["dashboard"] = () => new DashboardPage(this),
        ["sysinfo"] = () => new SystemInfoPage(this),
        ["history"] = () => new HistoryPage(this),
        ["optimization"] = () => new TweaksOverviewPage(this),
        ["tweaks"] = () => AllList("All Tweaks", "Every tweak, action and tool. Switch tweaks on or off, then apply them together; they are backed up and can be undone."),
        ["library"] = () => new TweaksPage(this, new ListSpec("Favorites and Collections", "Settings you starred, used recently or grouped yourself. They are the same settings as in the categories.", Entries(), [RailNode.From(Taxonomy.Categories[0])]) { IsLibrary = true }),
        ["bench"] = () => new BenchOverviewPage(this),
        ["benchcpu"] = () => new BenchCategoryPage(this, "Processor Benchmark", BenchCategory.Cpu),
        ["benchgpu"] = () => new BenchCategoryPage(this, "Graphics Benchmark", BenchCategory.Gpu),
        ["benchmemory"] = () => new BenchCategoryPage(this, "Memory Benchmark", BenchCategory.Memory),
        ["benchstorage"] = () => new BenchCategoryPage(this, "Storage Benchmark", BenchCategory.Storage),
        ["benchgaming"] = () => new BenchGamingPage(this),
        ["benchsystem"] = () => new BenchCategoryPage(this, "Responsiveness Benchmark", BenchCategory.Responsiveness, BenchCategory.Latency),
        ["benchcompare"] = () => new BenchComparePage(this),
        ["benchhistory"] = () => new BenchHistoryPage(this),
        ["monitor"] = () => new MonitorPage(this),
        ["processes"] = () => new ProcessesPage(),
        ["devices"] = () => new DevicesPage(),
        ["features"] = () => new FeaturesPage(this),
        ["pending"] = () => AllList("Pending Changes",
            "Recommended changes that aren't in place on this PC yet, and anything only partly applied. Select them all or pick individually, then apply.", "todo"),
        ["applied"] = () => AllList("Applied Tweaks",
            "Tweaks currently in place on this PC, read from the registry. Switch one off and apply to restore its original values.", "applied"),
        ["services"] = () => new ServicesPage(this),
        ["startup"] = () => new StartupPage(this),
        ["storage"] = () => new StoragePage(this),
        ["diskhealth"] = () => new DiskHealthPage(),
        ["installed"] = () => new InstalledAppsPage(),
        ["tasks"] = () => new ScheduledTasksPage(),
        ["winupdate"] = () => new UpdateStatusPage(this),
        ["profiles"] = () => new ProfilesPage(this),
        ["backups"] = () => new BackupsPage(this),
        ["compare"] = () => new ComparePage(this),
        ["power"] = () => new PowerPage(this),
        ["netdiag"] = () => new NetDiagnosticsPage(this),
        ["netlatency"] = () => new NetLatencyPage(this),
        ["netstability"] = () => new NetStabilityPage(this),
        ["netprofiles"] = () => new NetProfilesPage(this),
        ["netdns"] = () => new NetDnsPage(this),
        ["nettcp"] = () => new NetTcpPage(this),
        ["netadapter"] = () => new NetSettingsPage(this, NetPageScope.Adapter),
        ["netethernet"] = () => new NetSettingsPage(this, NetPageScope.Ethernet),
        ["netwifi"] = () => new NetSettingsPage(this, NetPageScope.WiFi),
        ["netadvanced"] = () => new NetSettingsPage(this, NetPageScope.Advanced),
        ["netrecovery"] = () => new NetRecoveryPage(this),
        ["checker"] = () => new CheckerPage(this),
        ["verify"] = () => new VerifyPage(this),
        ["master"] = () => new MasterPage(this),
        ["nvidia"] = () => new NvidiaPage(this),
        ["gsync"] = () => new GsyncPage(this),
        ["gpudebloat"] = () => new GpuDebloaterPage(this),
        ["hw-overview"] = () => Hardware("hw-overview", null),
        ["hw-cpu"] = () => Hardware("hw-cpu", HardwareInventory.Cpu),
        ["hw-gpu"] = () => Hardware("hw-gpu", HardwareInventory.Gpu),
        ["hw-memory"] = () => Hardware("hw-memory", HardwareInventory.Memory),
        ["hw-board"] = () => Hardware("hw-board", HardwareInventory.Board),
        ["hw-storage"] = () => Hardware("hw-storage", HardwareInventory.Storage),
        ["hw-network"] = () => Hardware("hw-network", HardwareInventory.Network),
        ["drivercenter"] = () => new DriverCenterPage(this),
        ["driverbuilder"] = () => new DriverBuilderPage(this),
        ["bios"] = () => new ScewinPage(this),
        ["playbooks"] = () => new PlaybooksPage(this),
        ["settings"] = () => new SettingsPage(this),
        ["appearance"] = () => new AppearancePage(this),
        ["advanced"] = () => new AdvancedPage(this),
        ["updates"] = () => new UpdatesPage(this),
        ["about"] = () => new AboutPage(this),
    };

    private void BuildNavigation()
    {
        var catalog = DefinitionCatalog.Default;
        if (catalog.Problems.Count > 0) Log.Warn($"{catalog.Problems.Count} definition problem(s); see earlier log lines.");

        var factories = PageFactories();
        // App modules: one page per app definition, after the built-in pages of their area.
        var apps = catalog.ByGroup("app").Select(c => new NavPage(c.Id, c.Title, c.Description, "app debloat " + (c.App?.Name ?? ""), c.App?.Name)).ToList();
        foreach (var area in NavCatalog.AllAreas)
            _areas.Add(area.Key == NavCatalog.Apps && apps.Count > 0 ? area with { Pages = [.. apps, .. area.Pages.Where(p => p.Key != NavCatalog.CategoryPage(NavCatalog.Apps))] } : area with { Pages = area.Pages.Where(Available).ToList() });
        foreach (var c in catalog.ByGroup("app")) { var category = c; factories.Add(c.Id, () => AppList(category)); }
        foreach (var c in Taxonomy.Categories) { var category = c; factories.Add(NavCatalog.CategoryPage(c.Path), () => CategoryList(category)); }

        foreach (var g in NavCatalog.Groups) AddGroup(g);
        foreach (var area in _areas)
        {
            foreach (var p in area.Pages)
                _pages[p.Key] = factories.TryGetValue(p.Key, out var f) ? f : throw new InvalidOperationException($"No page is registered for '{p.Key}'.");
            AddArea(area);
        }

        // Page headers link to related pages in other areas.
        PageContext.Navigate = Navigate;
        foreach (var page in _areas.SelectMany(a => a.Pages))
            PageContext.Register(page.Title, NavCatalog.Related.GetValueOrDefault(page.Key, []).Where(_pages.ContainsKey)
                .Select(k => (k, NavCatalog.Find(k)!.Title)).ToList());
    }

    /// <summary>A sidebar category: its header, the entries under it, and its icon on the collapsed sidebar.</summary>
    private sealed record GroupView(NavGroup Group, Button Header, StackPanel Items, RadioButton Rail);

    private readonly Dictionary<string, GroupView> _groups = new();
    /// <summary>The page last open in each category, for Ctrl+1 to Ctrl+6.</summary>
    private readonly Dictionary<string, string> _lastInGroup = new();

    private void AddGroup(NavGroup group)
    {
        var header = new Button { Style = (Style)FindResource("NavGroup"), Content = group.Title };
        var items = new StackPanel { Margin = new Thickness(0, 0, 0, 6) };
        header.Click += (_, _) => ShowGroup(group.Key, items.Visibility != Visibility.Visible, save: true);
        NavPanel.Children.Add(header);
        NavPanel.Children.Add(items);

        var rail = new RadioButton { Style = (Style)FindResource("NavItem"), Content = group.Title, Tag = group.Icon, ToolTip = group.Title, GroupName = "Rail" };
        System.Windows.Automation.AutomationProperties.SetName(rail, group.Title);
        rail.Click += (_, _) => OpenFlyout(group, rail);
        NavRail.Children.Add(rail);
        _groups[group.Key] = new(group, header, items, rail);
        ShowGroup(group.Key, AppSettings.Current.OpenGroups.Contains(group.Key), save: false);
    }

    /// <summary>
    /// Whether this PC has the hardware a page is for. Reads the display adapters directly: the full hardware summary is
    /// too slow to wait for before the window opens.
    /// </summary>
    private static bool Available(NavPage page) => page.Requires switch
    {
        null => true,
        "nvidia" => Amethyst.Core.Gpu.GpuDetection.Adapters().Any(a => a.Vendor == Amethyst.Core.Gpu.GpuVendor.Nvidia),
        var other => HardwareFacts.Has(other),
    };


    private void AddArea(NavArea area)
    {
        var rb = new RadioButton { Content = area.Title, Tag = area.Icon, Style = (Style)FindResource("NavItem"), ToolTip = area.Description };
        ToolTipService.SetInitialShowDelay(rb, 700);
        System.Windows.Automation.AutomationProperties.SetName(rb, area.Title);
        rb.Click += (_, _) => OpenArea(area);
        _nav[area.Key] = rb;
        (_groups.TryGetValue(area.Group, out var g) ? g.Items : NavBottom).Children.Add(rb);
    }

    private void OpenArea(NavArea area) => Navigate(_lastPage.GetValueOrDefault(area.Key, area.Pages[0].Key));

    /// <summary>Folds a category away or opens it. Only a click is remembered; opening one to show the current page isn't.</summary>
    private void ShowGroup(string key, bool show, bool save)
    {
        var g = _groups[key];
        g.Items.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        g.Header.Tag = show ? "\uE70D" : "\uE76C";
        System.Windows.Automation.AutomationProperties.SetName(g.Header, $"{g.Group.Title}, {(show ? "expanded" : "collapsed")}");
        UpdateGroup(key);
        if (!save) return;
        if (show) Motion.Reveal(g.Items, 110);
        var open = AppSettings.Current.OpenGroups;
        open.Remove(key);
        if (show) open.Add(key);
        AppSettings.Current.Save();
    }

    /// <summary>Opens or folds every category, for the page renderer.</summary>
    public void SidebarGroups(bool open) { foreach (var key in _groups.Keys) ShowGroup(key, open, save: true); }

    /// <summary>A folded category still says that the current page or something new is inside it.</summary>
    private void UpdateGroup(string key)
    {
        var g = _groups[key];
        var folded = g.Items.Visibility != Visibility.Visible;
        var badge = _areas.Where(a => a.Group == key && _nav.ContainsKey(a.Key)).Select(a => Shell.GetBadge(_nav[a.Key])).FirstOrDefault(b => b != null);
        Shell.SetBadge(g.Header, folded ? badge : null);
        Shell.SetBadge(g.Rail, badge);
        Shell.SetCurrent(g.Header, folded && _areas.FirstOrDefault(a => a.Key == _currentArea)?.Group == key);
    }

    /// <summary>On the collapsed sidebar, a category's entries open beside its icon.</summary>
    private void OpenFlyout(NavGroup group, RadioButton rail)
    {
        MarkCurrent(); // the click ticked this category; the mark belongs to the one that is open
        FlyoutList.Children.Clear();
        FlyoutList.Children.Add(new TextBlock { Text = group.Title, Style = (Style)FindResource("Eyebrow"), Margin = new Thickness(12, 4, 12, 6) });
        foreach (var area in _areas.Where(a => a.Group == group.Key))
        {
            var item = new RadioButton { Style = (Style)FindResource("NavItem"), Content = area.Title, Tag = area.Icon, IsChecked = area.Key == _currentArea, GroupName = "Flyout", ToolTip = area.Description };
            ToolTipService.SetInitialShowDelay(item, 700);
            System.Windows.Automation.AutomationProperties.SetName(item, area.Title);
            Shell.SetBadge(item, Shell.GetBadge(_nav[area.Key]));
            item.Click += (_, _) => { NavFlyout.IsOpen = false; OpenArea(area); };
            FlyoutList.Children.Add(item);
        }
        NavFlyout.PlacementTarget = rail;
        NavFlyout.IsOpen = true;
        Motion.Reveal(FlyoutList, 110);
        Dispatcher.BeginInvoke(() => FlyoutList.Children.OfType<RadioButton>().OrderByDescending(b => b.IsChecked == true).FirstOrDefault()?.Focus(), System.Windows.Threading.DispatcherPriority.Input);
    }

    private void MarkCurrent()
    {
        var group = _areas.FirstOrDefault(a => a.Key == _currentArea)?.Group;
        foreach (var g in _groups.Values) g.Rail.IsChecked = g.Group.Key == group;
    }

    public void Navigate(string key)
    {
        // Apps has one page per app and no list over all of them.
        if (key == NavCatalog.CategoryPage(NavCatalog.Apps)) key = _areas.First(a => a.Key == NavCatalog.Apps).Pages[0].Key;
        var area = _areas.FirstOrDefault(a => a.Pages.Any(p => p.Key == key));
        if (area == null)
        {
            // A link to a page that doesn't exist (an app module whose definition is missing, or a typo).
            Log.Warn($"Navigation: no page '{key}'");
            return;
        }
        if (SearchLayer.Visibility == Visibility.Visible) CloseSearch();
        if (_currentPage != null && _currentPage != key && !_inHistory) { _back.Push(_currentPage); _forward.Clear(); }
        _currentPage = key;
        _currentArea = area.Key;
        _lastPage[area.Key] = key;
        _nav[area.Key].IsChecked = true;
        if (_groups.ContainsKey(area.Group))
        {
            _lastInGroup[area.Group] = key;
            Dispatcher.BeginInvoke(() => _nav[area.Key].BringIntoView(), System.Windows.Threading.DispatcherPriority.Background);
        }
        // A category opened only because the current page is in it folds again once the page is left.
        foreach (var g in _groups.Keys) ShowGroup(g, g == area.Group || AppSettings.Current.OpenGroups.Contains(g), save: false);
        MarkCurrent();
        BuildTabs(area, key);
        if (key != "dashboard" && area.Key != NavCatalog.Settings) UserLibrary.Current.TouchPage(key);
        Show(key);
    }

    private string? _currentPage;
    private bool _inHistory;
    private readonly Stack<string> _back = new(), _forward = new();

    /// <summary>Back and Forward, as in a browser: moves to the top of one stack and leaves this page on the other.</summary>
    private void GoHistory(Stack<string> from, Stack<string> to)
    {
        if (from.Count == 0 || _currentPage == null) return;
        to.Push(_currentPage);
        _inHistory = true;
        try { Navigate(from.Pop()); }
        finally { _inHistory = false; }
        UpdateHistoryButtons();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => GoHistory(_back, _forward);
    private void Forward_Click(object sender, RoutedEventArgs e) => GoHistory(_forward, _back);

    private void UpdateHistoryButtons()
    {
        BackButton.IsEnabled = _back.Count > 0;
        ForwardButton.IsEnabled = _forward.Count > 0;
    }

    /// <summary>Pages that only show what they read, so opening them again loses nothing. F5 leaves the others alone.</summary>
    private static readonly HashSet<string> Refreshable = ["dashboard", "sysinfo", "devices", "features", "storage", "diskhealth", "installed", "tasks", "winupdate", "startup", "history", "backups"];

    /// <summary>Where you are, and the entry's pages as tabs when it has more than one.</summary>
    private void BuildTabs(NavArea area, string current)
    {
        UpdateHistoryButtons();
        CrumbGroup.Text = NavCatalog.GroupOf(area)?.Title ?? "";
        CrumbArea.Text = area.Title;
        Tabs.Children.Clear();
        TabDivider.Visibility = area.Pages.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        if (area.Pages.Count > 1) foreach (var p in area.Pages)
        {
            var key = p.Key;
            var tab = new RadioButton { Content = p.TabLabel, Style = (Style)FindResource("AreaTab"), IsChecked = key == current, GroupName = "tabs_" + area.Key, ToolTip = p.Description };
            ToolTipService.SetInitialShowDelay(tab, 600);
            System.Windows.Automation.AutomationProperties.SetName(tab, p.Title);
            Shell.SetBadge(tab, _badges.GetValueOrDefault(key));
            tab.Click += (_, _) =>
            {
                Navigate(key);
                // The strip was rebuilt; keep keyboard focus on the tab that was used.
                Tabs.Children.OfType<RadioButton>().FirstOrDefault(t => t.IsChecked == true)?.Focus();
            };
            Tabs.Children.Add(tab);
        }
        FitTopBar();
        if (Tabs.Children.OfType<RadioButton>().FirstOrDefault(t => t.IsChecked == true) is { } open)
            Dispatcher.BeginInvoke(() => open.BringIntoView(), System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>Tabs come first. When they don't fit, the breadcrumb gives way: the category, then the entry's name.</summary>
    private void FitTopBar()
    {
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        CrumbGroupPart.Visibility = CrumbGroup.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        Crumb.Visibility = Visibility.Visible;
        if (TopBar.ActualWidth <= 0 || Tabs.Children.Count == 0) return;
        Tabs.Measure(infinite);
        bool Fits() { Crumb.Measure(infinite); return Crumb.DesiredSize.Width + Tabs.DesiredSize.Width + 150 <= TopBar.ActualWidth; }
        if (Fits()) return;
        CrumbGroupPart.Visibility = Visibility.Collapsed;
        if (!Fits()) Crumb.Visibility = TabDivider.Visibility = Visibility.Collapsed;
    }

    /// <summary>The wheel moves along the tabs when there are more than fit.</summary>
    private void Tabs_Wheel(object sender, MouseWheelEventArgs e)
    {
        if (TabScroller.ScrollableWidth <= 0) return;
        TabScroller.ScrollToHorizontalOffset(TabScroller.HorizontalOffset - e.Delta / 2.0);
        e.Handled = true;
    }

    private void SetBadge(string pageKey, string? value)
    {
        _badges[pageKey] = value;
        var area = _areas.First(a => a.Pages.Any(p => p.Key == pageKey));
        Shell.SetBadge(_nav[area.Key], value);
        if (_groups.ContainsKey(area.Group)) UpdateGroup(area.Group);
        if (_currentArea != area.Key) return;
        var i = area.Pages.ToList().FindIndex(p => p.Key == pageKey);
        if (i < Tabs.Children.Count) Shell.SetBadge(Tabs.Children[i], value);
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

    private void Collapse_Click(object sender, RoutedEventArgs e) => ToggleSidebar();

    public void ToggleSidebar()
    {
        var collapse = !AppSettings.Current.SidebarCollapsed;
        AppSettings.Current.SidebarCollapsed = collapse;
        AppSettings.Current.Save();
        SetCollapsed(collapse, animate: true);
    }

    private void SetCollapsed(bool collapsed, bool animate)
    {
        Shell.SetCompact(Sidebar, collapsed);
        NavFlyout.IsOpen = false;
        NavPanel.Visibility = Brand.Visibility = SearchField.Visibility = VersionText.Visibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        NavRail.Visibility = SearchIcon.Visibility = collapsed ? Visibility.Visible : Visibility.Collapsed;
        CollapseButton.HorizontalAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Right;
        CollapseButton.Margin = collapsed ? new Thickness(0) : new Thickness(0, 0, 10, 0);
        CollapseButton.ToolTip = collapsed ? "Expand the sidebar (Ctrl+B)" : "Collapse the sidebar (Ctrl+B)";
        System.Windows.Automation.AutomationProperties.SetName(CollapseButton, collapsed ? "Expand the sidebar" : "Collapse the sidebar");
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

    // ---------- Status, updates and notifications ----------

    /// <summary>
    /// The pending count on Tweaks. Called whenever a page has just read every tweak (the dashboard,
    /// the tweak views), so there is nothing to poll.
    /// </summary>
    public void SetPending(int recommended) => SetBadge("pending", recommended > 0 ? recommended.ToString() : null);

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
                // Reading a run is work: one from before the last start of Windows can't be waiting for a restart.
                var run = PlaybookExecutor.LatestRun(p.Id, since: PlaybookExecutor.LastBoot);
                if (run is { Interrupted: true })
                    items.Add(($"{p.Title} was interrupted", $"The run of {run.Started:g} stopped before it finished. Apply it again, or roll back what it changed.", () => OpenPlaybook(id)));
                else if (run != null && run.Count(ActionOutcome.Applied) > 0)
                    items.Add(($"Restart to finish {p.Title}", $"Applied {run.Finished:g}. Some changes take effect after a restart.", () => OpenPlaybook(id)));
            }
        }
        catch (Exception ex) { Log.Warn("Notifications: " + ex.Message); }

        NotifyDot.Visibility = items.Count > 0 && AppSettings.Current.ShowNotificationDot ? Visibility.Visible : Visibility.Collapsed;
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
        var control = Keyboard.Modifiers == ModifierKeys.Control;
        if (e.Key == Key.K && control) { OpenSearch(); e.Handled = true; return; }
        if (SearchLayer.Visibility == Visibility.Visible)
        {
            if (e.Key == Key.Escape) { CloseSearch(); e.Handled = true; }
            return;
        }
        // With Alt held, WPF reports the real key as SystemKey.
        var alt = Keyboard.Modifiers == ModifierKeys.Alt && e.Key == Key.System ? e.SystemKey : Key.None;
        if (alt == Key.Left) GoHistory(_back, _forward);
        else if (alt == Key.Right) GoHistory(_forward, _back);
        else if (e.Key == Key.F5 && _currentPage != null && Refreshable.Contains(_currentPage)) Show(_currentPage);
        else if (e.Key == Key.F1) Dialog.Show(this, "Keyboard shortcuts", "", DialogKind.Info, Shortcuts.Select(s => $"{s.Keys}:  {s.Does}"));
        else if (control && e.Key == Key.OemComma) Navigate("settings");
        else if (control && e.Key == Key.B) ToggleSidebar();
        else if (control && e.Key is >= Key.D1 and <= Key.D9 && NavCatalog.Groups.ElementAtOrDefault(e.Key - Key.D1) is { } group) Navigate(_lastInGroup.GetValueOrDefault(group.Key, _areas.First(a => a.Group == group.Key).Pages[0].Key));
        else return;
        e.Handled = true;
    }

    public static IReadOnlyList<(string Keys, string Does)> Shortcuts { get; } =
    [
        ("Ctrl+K", "Search everything"), ("Ctrl+1 to Ctrl+6", "Open a category, in sidebar order"), ("Ctrl+B", "Collapse or expand the sidebar"), ("Alt+Left, Alt+Right", "Back and forward (or the mouse's side buttons)"),
        ("F5", "Read the page again, on pages that only show information"), ("Ctrl+Comma", "Settings"), ("F1", "This list"), ("Esc", "Close search or a dialog"),
    ];

    /// <summary>One-shot: started by a toast, stopped when it hides it.</summary>
    private readonly System.Windows.Threading.DispatcherTimer _toast = new() { Interval = TimeSpan.FromSeconds(3) };

    /// <summary>Confirms something small that worked, without a dialog to close. Problems always get a dialog.</summary>
    public void Toast(string text)
    {
        ToastText.Text = text;
        ToastHost.Visibility = Visibility.Visible;
        Motion.Reveal(ToastHost, 120);
        _toast.Stop();
        _toast.Start();
    }

    private void SearchButton_Click(object sender, RoutedEventArgs e) => OpenSearch();

    private void SearchLayer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource == SearchLayer) CloseSearch();
    }

    /// <param name="query">Typed into the box to begin with.</param>
    public void OpenSearch(string? query = null)
    {
        if (_searchPanel == null)
        {
            _searchPanel = new SearchPanel
            {
                RecentPages = () => UserLibrary.Current.Pages.Where(k => k != _currentPage).Select(k => (Key: k, Page: Describe(k))).Where(p => p.Page != null).Take(5)
                    .Select(p => new SearchEntry("Recent page", p.Page!.Value.Title, p.Page.Value.Place, SearchSources.Page, p.Key)).ToList(),
            };
            _searchPanel.Close += CloseSearch;
            _searchPanel.Open += OpenSearchResult;
            SearchHost.Content = _searchPanel;
        }
        SearchLayer.Visibility = Visibility.Visible;
        Motion.Reveal(_searchPanel, 120);
        _searchPanel.SetIndex(_searchIndex);
        _searchPanel.Reset(query);
        if (_searchIndex == null && _searchBuild == null) _searchBuild = BuildSearchIndexAsync();
    }

    private async Task BuildSearchIndexAsync()
    {
        try
        {
            var pages = _areas.SelectMany(a => a.Pages.Select(p => (p.Key, p.Title, p.Description, Place(a), p.Keywords))).ToList();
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

    /// <summary>"Optimization › Network Optimizer", as search results show it.</summary>
    private static string? Place(NavArea a) => NavCatalog.GroupOf(a) is { } g ? a.Pages.Count > 1 ? $"{g.Title} › {a.Title}" : g.Title : a.Title;

    /// <summary>A page's title, icon and place, for lists of pages outside the sidebar. Null when the page no longer exists.</summary>
    public (string Title, string Icon, string Place)? Describe(string key)
    {
        var area = _areas.FirstOrDefault(a => a.Pages.Any(p => p.Key == key));
        return area == null ? null : (area.Pages.First(p => p.Key == key).Title, area.Icon, Place(area) ?? "");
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
            case SearchSources.Playbook when id != null: OpenPlaybook(id); break;
            case SearchSources.PlaybookEntry when id != null:
                Navigate("verify");
                (PageHost.Content as VerifyPage)?.ShowEntry(id);
                break;
            case SearchSources.CheckArea when id != null:
                Navigate("checker");
                (PageHost.Content as CheckerPage)?.ShowText(e.Title);
                break;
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
            case LibrarySearch.Target when id != null: OpenItem(id); break;
            default: Navigate(e.Target); break;
        }
    }

    // ---------- Tweaks and tools ----------

    /// <summary>Opens a tool, or a tweak in its category with its details open.</summary>
    public void OpenItem(string id)
    {
        if (LibraryCatalog.Find(id) is not { } e) return;
        if (e.Tool != null) { OpenTool(e.Tool); return; }
        Navigate(e.Tweak!.Category?.Group == "app" ? e.Tweak.Category.Id : NavCatalog.CategoryPage(Taxonomy.Root(e.Path)));
        (PageHost.Content as TweaksPage)?.ShowItem(id);
    }

    public void OpenTool(Tool t)
    {
        UserLibrary.Current.Touch(t.Id);
        if (t.Kind != ToolKind.Page) { Native.Open(t); return; }
        Navigate(t.Target);
        if (t.Args != null) (PageHost.Content as ServicesPage)?.ShowFilter(t.Args);
    }

    /// <summary>A category or subcategory, by its path in the taxonomy.</summary>
    public void OpenCategory(string path)
    {
        var app = DefinitionCatalog.Default.ByGroup("app").FirstOrDefault(c => LibraryCatalog.Find(c.Tweaks[0].Id)?.IsIn(string.Join('/', path.Split('/').Take(2))) == true);
        Navigate(app != null && path.Contains('/') ? app.Id : NavCatalog.CategoryPage(Taxonomy.Root(path)));
        if (path.Contains('/')) (PageHost.Content as TweaksPage)?.ShowItem(path);
    }

    public void OpenTag(string tag)
    {
        Navigate("tweaks");
        (PageHost.Content as TweaksPage)?.ShowTag(tag);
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
            Dialog.Show(this, "Nothing to import", "Drop .apbx playbooks or NVIDIA Profile Inspector .nip files onto Amethyst. BIOS setting files (.txt, .json) can be dropped on the BIOS Optimizer page.",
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
            SetBadge("updates", AvailableUpdate != null ? "New" : null);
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
