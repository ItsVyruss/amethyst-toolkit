namespace Amethyst.Core.Navigation;

/// <summary>
/// One page. <see cref="Tab"/> is its short label in the area's tab strip (the title when null) and
/// <see cref="Keywords"/> are extra words global search matches (synonyms, old names).
/// </summary>
/// <param name="Requires">Hardware the page is for, as in <see cref="Library.HardwareFacts"/>. Without it the page isn't shown.</param>
public sealed record NavPage(string Key, string Title, string Description, string Keywords = "", string? Tab = null, string? Requires = null)
{
    public string TabLabel => Tab ?? Title;
}

/// <summary>A sidebar category: a labelled group of entries that can be folded away. Collapsed to icons, the sidebar shows one icon per category.</summary>
public sealed record NavGroup(string Key, string Title, string Icon);

/// <summary>One sidebar entry. Its pages are shown as tabs; the first one opens by default.</summary>
/// <param name="Group">The key of the category it is listed under.</param>
public sealed record NavArea(string Key, string Title, string Icon, string Description, IReadOnlyList<NavPage> Pages, string Group);

/// <summary>
/// The app's information architecture: the sidebar's categories, the entries in each, the pages behind an entry, and the
/// pages in other entries that a page links to. Every feature has exactly one place. Tweak categories come from
/// <see cref="Library.Taxonomy"/> and sit next to the pages for the same subject. The window builds the sidebar and tabs
/// from this, binding each key to a page; app modules (one per definition file in the "app" group) are put in front of the
/// <see cref="Apps"/> entry's pages at run time. Kept in Core, without UI types, so its consistency is unit-tested.
/// </summary>
public static class NavCatalog
{
    public const string Tweaks = "tweaks", Playbooks = "playbooks", Network = "network", Apps = "apps", Settings = "app";

    private const string Home = "home", Optimization = "optimization", HardwareGroup = "hardware", Gaming = "gaming", Performance = "performance", Management = "management";

    /// <summary>The sidebar's categories, top to bottom. Settings is pinned to the bottom and stands alone.</summary>
    public static IReadOnlyList<NavGroup> Groups { get; } =
    [
        new(Home, "Home", "\uE80F"),
        new(Optimization, "Optimization", "\uE9E9"),
        new(HardwareGroup, "Hardware", "\uE950"),
        new(Gaming, "Gaming", "\uE7FC"),
        new(Performance, "Performance", "\uE9D2"),
        new(Management, "Management", "\uE81C"),
    ];

    /// <summary>The page that lists a category's tweaks and tools.</summary>
    public static string CategoryPage(string category) => "cat-" + category;

    /// <summary>A tweak category's list as a page. Its description and search words come from the taxonomy, so they are written once.</summary>
    private static NavPage Category(string key, string title, string? tab = null)
    {
        var node = Library.Taxonomy.Find(key)!;
        var subcategories = string.Join(' ', node.SelfAndDescendants().Select(n => n.Title));
        return new(CategoryPage(key), title, node.Description, subcategories.ToLowerInvariant(), tab);
    }

    /// <summary>An entry with a single page, which gives it its name and description.</summary>
    private static NavArea Single(string group, string key, string icon, NavPage page) => new(key, page.Title, icon, page.Description, [page], group);

    public static IReadOnlyList<NavArea> Areas { get; } =
    [
        // ---- Home
        Single(Home, "home", "\uE80F",
            new("dashboard", "Dashboard", "This PC, what's applied and what still needs attention.", "home overview status summary hardware quick actions recent activity")),
        new("checker", "PC Checker", "\uE9D5", "Compares this PC with the playbook and documented values, and shows what is missing or set differently.",
        [
            new("checker", "PC Checker", "Compares this PC with the playbook and documented values, and shows what is missing or set differently.",
                "scan optimize score check verify health problems fix missing incorrect quality of life system diagnostics", "Results"),
            new("verify", "Playbook Verification", "Every playbook entry with what it should be, what this PC says, and what can't be told.",
                "playbook check applied verified entries report proof amethyst os", "Playbook entries"),
        ], Home),

        // ---- Optimization
        new(Tweaks, "Windows Optimizer", "\uE8F1", "Every Windows setting Amethyst offers, by category.",
        [
            new("optimization", "Windows Optimizer", "Every category, with what is applied and recommended in each.", "windows optimization tweaks categories browse overview", "Overview"),
            new("tweaks", "All Tweaks", "Every tweak, maintenance action and tool in one list, with filters and sorting.", "tweaks optimize registry windows list everything all tweaks", "All tweaks"),
            new("pending", "Pending Changes", "Recommended tweaks that aren't applied on this PC yet, and tweaks that need attention.", "todo recommended to do attention", "Pending"),
            new("applied", "Applied Tweaks", "Tweaks currently in place on this PC.", "done in place active", "Applied"),
            new("library", "Favorites and Collections", "Favorite settings, recently used ones and your own collections.", "favorite star bookmark collection recent my setup", "Favorites"),
        ], Optimization),
        Single(Optimization, "master", "\uE73A",
            new("master", "Master Profile", "One profile made from all the others, fitted to this PC's hardware. Apply, inspect or restore it.",
                "amethyst master profile recommended everything best preset merge hardware restore")),
        // Whole-system packages, not single settings: they have their own entry, apart from the tweaks.
        Single(Optimization, Playbooks, "\uE7B8",
            new("playbooks", "Playbooks", "Import, apply, check and roll back AME Windows playbooks (.apbx), such as Amethyst OS.",
                "debloat playbook playbooks apbx ame wizard amethyst os import")),
        Single(Optimization, "system", "\uEC50", Category("system", "Explorer and System")),
        Single(Optimization, "privacy", "\uE72E", Category("privacy", "Privacy")),
        new(Apps, "Debloat", "\uE71D", "Privacy and clutter settings for supported apps, and every program installed on this PC.",
        [
            Category(Apps, "App Settings"),
            new("installed", "Installed Apps", "Desktop programs on this PC with their size, version and publisher.", "debloat programs software uninstall remove size publisher applications", "Installed apps"),
        ], Optimization),
        new("services", "Services", "\uE9F9", "Windows services: what each does, what needs it and how it starts.",
        [
            new("services", "Windows Services", "Windows services: what each does, what needs it and how it starts.", "background service disable manual automatic spooler", "All services"),
            Category("services", "Service Tweaks", "Tweaks and tools"),
        ], Optimization),
        Single(Optimization, "startup", "\uE7E8",
            new("startup", "Startup Apps", "Programs that start when you sign in.", "startup manager autostart autorun boot sign-in login")),
        Single(Optimization, "tasks", "\uE823",
            new("tasks", "Scheduled Tasks", "What Windows and other programs run on a schedule.", "task scheduler schedule background automatic updater")),
        new("cleanup", "Storage Cleanup", "\uE74D", "See what takes up space and free it.",
        [
            new("storage", "Storage Use", "Free space, and what temporary files and caches take up.",
                "disk space temp files cache shader cache recycle bin cleanup analyzer full free", "Storage use"),
            Category("cleanup", "Cleanup Actions", "Cleanup actions"),
        ], Optimization),
        // Pick a profile, fine-tune setting by setting, then undo. Measuring lives under Performance.
        new(Network, "Network Optimizer", "\uE968", "DNS, TCP/IP, adapters and network profiles, with a way back for each change.",
        [
            Category(Network, "Network Settings", "Settings"),
            new("netprofiles", "Network Profiles", "Driver defaults, Maximum Stability or your own saved settings, previewed against this PC.",
                "network preset defaults balanced stability custom restore", "Profiles"),
            new("netdns", "DNS", "DNS servers per adapter, presets, the DNS cache and resolver comparison.",
                "network dns resolver name server cloudflare google quad9 opendns flush cache"),
            new("nettcp", "TCP/IP", "See TCP settings and put back Windows' defaults, check the MTU, and set IPv4/IPv6 and the network profile.",
                "network tcp ip ipv4 ipv6 mtu autotuning congestion netsh nagle"),
            new("netadapter", "Network Adapter", "RSS, RSC, interrupt moderation, offloads, buffers and power management for wired and wireless adapters.",
                "network nic driver offload interrupt moderation rss buffers", "Adapter"),
            new("netethernet", "Ethernet", "Speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet for wired adapters.",
                "network wired lan duplex flow control jumbo eee green"),
            new("netwifi", "Wi-Fi", "Signal, channel, band and supported standards; Wi-Fi-only adapter settings and wireless power saving.",
                "network wireless wlan wifi signal channel band roaming"),
            new("netadvanced", "Advanced Network Settings", "Every advanced property your network drivers expose.",
                "network driver advanced properties vendor", "Advanced"),
            new("netrecovery", "Reset and Recovery", "Network change history with undo, full restore, backup export and recovery commands.",
                "network reset winsock undo restore backup rollback recovery", "Recovery"),
        ], Optimization),
        new("features", "Windows Features", "\uE74C", "Virtualization, WSL, Windows Sandbox and optional components.",
        [
            new("features", "Feature Status", "Whether virtualization, VBS, Hyper-V, WSL, Sandbox and optional components are on.",
                "windows features virtualization vbs hvci hyper-v wsl sandbox memory integrity core isolation optional component", "Status"),
            Category("features", "Feature Settings", "Tools"),
        ], Optimization),

        // ---- Hardware
        new("hardware", "Hardware Intelligence", "\uE977", "What is in this PC and how it is running: every component, with its driver.",
        [
            new("hw-overview", "Hardware Overview", "Every component in this PC. Open a row for the details.", "hardware specs pc components parts information", "Overview"),
            new("hw-cpu", "Processor", "Model, architecture, cores, speeds and cache.", "cpu processor cores threads cache clock hardware", "CPU"),
            new("hw-gpu", "Graphics Cards and Screens", "Graphics cards with their memory and features, and the screens connected to them.", "gpu graphics card vram monitor display refresh rate hdr vrr g-sync freesync hardware", "GPU"),
            new("hw-memory", "Memory Modules", "Installed memory, its speed, and each module.", "ram memory ddr5 ddr4 module slot speed xmp expo hardware", "Memory"),
            new("hw-board", "Motherboard", "Motherboard, chipset and BIOS version.", "motherboard mainboard chipset bios version hardware", "Motherboard"),
            new("hw-storage", "Storage Drives", "Each drive with its interface, firmware and the health it reports.", "ssd hdd nvme drive disk firmware health hardware", "Storage"),
            new("hw-network", "Network Hardware", "Wired and wireless adapters with their driver versions.", "network adapter ethernet wifi nic driver version hardware", "Network"),
            new("sysinfo", "System Information", "Hardware and Windows details.", "system overview hardware specs cpu gpu memory ram motherboard windows version build", "System"),
            new("devices", "Devices and Drivers", "Connected devices with their driver version, date and maker, and any problem Windows reports.", "hardware driver usb bluetooth audio printer hid device manager", "Devices"),
        ], HardwareGroup),
        new("components", "Component and Device Tools", "\uE772", "Settings and Windows tools for the processor, graphics, memory, drives and connected devices.",
        [
            Category("performance", "CPU, GPU, Memory and Storage Tools", "Component tools"),
            Category("devices", "Device Settings", "Device settings"),
        ], HardwareGroup),
        new("power", "CPU and Power", "\uE945", "Power plans, processor limits, sleep and device power saving.",
        [
            new("power", "Power Plans", "Power plans and processor limits.", "high performance balanced power saver cpu processor state", "Power plans"),
            Category("power", "Power Settings", "Tools"),
        ], HardwareGroup),
        new("gpudriver", "GPU Driver Manager", "\uE7F4", "Install, build, roll back and trim the graphics driver.",
        [
            new("drivercenter", "Driver Center", "The installed graphics driver, NVIDIA's releases for this PC, installing one and rolling back.", "nvidia driver update install clean rollback backup 617.14 game ready studio geforce gpu", "Driver Center"),
            new("driverbuilder", "NVIDIA Driver Builder", "Make a driver package with only the parts you choose, from NVIDIA's own installer.", "nvidia driver builder custom debloat minimal nvcleanstall package physx telemetry nvidia app geforce experience"),
            new("gpudebloat", "GPU Driver Debloat", "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.",
                "gpu graphics driver drivers nvidia amd clean install debloat telemetry gpu driver manager", "Driver debloat"),
        ], HardwareGroup),
        Single(HardwareGroup, "diskhealth", "\uEDA2",
            new("diskhealth", "Storage Health", "What each disk reports about its health, wear and temperature.", "disk ssd hdd nvme smart health wear temperature drive failing")),
        Single(HardwareGroup, "firmware", "\uE950",
            new("bios", "BIOS Optimizer", "Recognise the board, compare its BIOS settings with documented values, and change, back up and undo them through AMI's SCEWIN.",
                "bios settings uefi scewin nvram ami firmware motherboard cpu memory auto check optimize")),

        // ---- Gaming
        Single(Gaming, "gaming", "\uE7FC", Category("gaming", "Gaming Optimizer")),
        new("nvidia", "NVIDIA", "\uE9E9", "NVIDIA driver profiles for games, and the driver's variable refresh settings.",
        [
            new("nvidia", "NVIDIA Profiles", "NVIDIA driver profiles (.nip) for games: apply, compare, back up and restore.",
                "nvidia profile inspector nip gpu graphics driver settings game profiles"),
            new("gsync", "G-SYNC & VRR", "NVIDIA's hidden variable refresh settings: frame doubling (LFC), smoothing, flicker, tearing and the cursor, with a preview and backups.",
                "gsync g-sync vrr variable refresh rate lfc low framerate compensation frame doubling oled flicker adaptive sync freesync stutter tearing hz monitor display nvidia", Requires: "nvidia"),
        ], Gaming),

        // ---- Performance
        new("benchmark", "Benchmark Lab", "\uEC4A", "Measures this PC with real workloads, and shows whether a change made it faster or slower.",
        [
            new("bench", "Benchmark Lab", "Measures this PC with real workloads, and shows whether a change made it faster or slower.",
                "benchmark test score performance speed measure quick full stability profile run", "Overview"),
            new("benchcpu", "Processor Benchmark", "Single and multi-thread speed, compression, memory-bound work and behaviour under sustained load.", "benchmark cpu single thread multi core score integer floating point compression sustained throttling", "CPU"),
            new("benchgpu", "Graphics Benchmark", "Rendering, compute, video memory, frame pacing and behaviour under sustained load.", "benchmark gpu graphics directx render compute vram bandwidth sustained throttling", "GPU"),
            new("benchmemory", "Memory Benchmark", "Read, write and copy bandwidth, and latency from the caches out to memory.", "benchmark ram memory bandwidth latency cache xmp expo", "Memory"),
            new("benchstorage", "Storage Benchmark", "Sequential and random speed of a drive, measured on a temporary file.", "benchmark ssd nvme hdd disk drive sequential random iops queue depth write speed", "Storage"),
            new("benchgaming", "Gaming Benchmark", "Average FPS, 1% and 0.1% lows and stutters of a real game, recorded or from a file.", "benchmark game fps frame time 1% low stutter presentmon capframex capture", "Gaming"),
            new("benchsystem", "Responsiveness Benchmark", "Starting programs, small files, timers, thread wake-ups and core-to-core latency.", "benchmark latency responsiveness timer jitter dpc core to core scheduling", "Responsiveness"),
            new("benchcompare", "Benchmark Comparisons", "The same tests before and after a change, with a verdict only when the numbers support one.", "benchmark compare before after difference optimization improved statistics", "Comparisons"),
            new("benchhistory", "Benchmark History", "Every saved session, trends over time, and exports.", "benchmark history sessions results export csv json report trend", "History"),
        ], Performance),
        new("monitoring", "Performance Monitor", "\uE9D2", "Live use of this PC, read only while the page is open.",
        [
            new("monitor", "Resource Monitor", "Processor, GPU, memory, video memory, disk and network use while this page is open.", "live cpu gpu ram vram disk network usage graph history performance monitoring", "Resources"),
            new("processes", "Processes", "What is running, with its processor and memory use.", "task manager running programs background cpu ram memory"),
        ], Performance),
        Single(Performance, "compare", "\uE9F3",
            new("compare", "Before and After", "Measure this PC before and after a change and compare the two.", "configuration comparison snapshot compare report performance measure export")),
        new("diagnostics", "Network Diagnostics", "\uE9D9", "Measurements that run only when you ask.",
        [
            new("netdiag", "Network Diagnostics", "Interfaces, drivers, addresses and DNS at a glance; tests that find whether a problem is the adapter, router, DNS or ISP.",
                "network troubleshoot internet connection adapter router isp test", "Connection"),
            new("netlatency", "Latency and Responsiveness", "Measure latency, jitter, packet loss and latency under load (bufferbloat).",
                "latency analysis network ping jitter packet loss bufferbloat lag speed test", "Latency"),
            new("netstability", "Network Stability", "Power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.",
                "network disconnect drops errors dhcp unstable", "Stability"),
        ], Performance),

        // ---- Management
        Single(Management, "recovery", "\uE777",
            new("backups", "Backups", "The original values Amethyst saved. Roll back one change or many, export and import.", "backup manager rollback center restore undo original export import")),
        Single(Management, "history", "\uE81C",
            new("history", "History and Rollback", "Everything Amethyst changed, and rollback for playbook runs.", "logs log undo revert changes activity recent")),
        Single(Management, "profiles", "\uE8FD",
            new("profiles", "Profiles", "Built-in and saved sets of Windows tweaks. Each is previewed before it is applied.",
                "configuration profiles preset gaming productivity low background default custom import export")),
        Single(Management, "winupdate", "\uE895",
            new("winupdate", "Windows Update Status", "When Windows last checked and installed updates, what failed and why, and whether a restart is waiting.",
                "update manager windows update history failed error code kb pending restart reboot paused")),
        Single(Management, "repair", "\uE90F", Category("repair", "Windows Repair")),
    ];

    /// <summary>Pinned to the bottom of the sidebar.</summary>
    public static NavArea Footer { get; } = new(Settings, "Settings", "\uE713", "App settings, updates and version.",
    [
        new("settings", "General", "Start page, launch checks, Gaming Mode and restore points.", "settings preferences options start page restore point gaming mode"),
        new("appearance", "Appearance", "Theme, animations, notifications and the sidebar.", "settings theme black dark color animation motion look sidebar dot"),
        new("updates", "Updates", "Check for and install Amethyst Toolkit updates from GitHub.", "update upgrade version release github"),
        new("advanced", "Advanced", "Administrator mode, logging and the data folder.", "settings administrator admin elevated log logs data folder reset defaults"),
        new("about", "About", "Version, license, privacy and keyboard shortcuts.", "license privacy version credits shortcuts keyboard"),
    ], Settings);

    /// <summary>
    /// Pages in other areas a page's header links to: next steps and the pages people confuse it with. Pages in the
    /// same area are one click away in the tabs, so they aren't repeated here.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> Related { get; } = new Dictionary<string, string[]>
    {
        ["sysinfo"] = ["diskhealth", "features"],
        ["hw-overview"] = ["monitor"],
        ["hw-storage"] = ["diskhealth", "storage"],
        ["hw-network"] = ["netadapter", "netdiag"],
        ["hw-board"] = ["bios"],
        ["hw-gpu"] = ["drivercenter", "gsync"],
        ["drivercenter"] = ["nvidia", "devices"],
        ["bench"] = ["compare", "monitor"],
        ["benchcompare"] = ["profiles", "compare"],
        ["benchstorage"] = ["storage"],
        ["benchgaming"] = ["nvidia"],
        ["benchsystem"] = ["netlatency"],
        ["gsync"] = ["backups", "sysinfo"],
        ["devices"] = ["drivercenter"],
        ["history"] = ["backups", "netrecovery", "playbooks"],
        ["applied"] = ["backups", "profiles"],
        ["profiles"] = ["master", "backups", "compare"],
        ["backups"] = ["history", "nvidia", "gsync"],
        ["services"] = ["backups", "processes"],
        ["compare"] = ["benchcompare", "profiles", "monitor"],
        ["monitor"] = ["compare", "netlatency"],
        ["processes"] = ["startup", "services"],
        ["startup"] = ["tasks", "services"],
        ["power"] = ["monitor"],
        ["features"] = ["sysinfo"],
        ["netdiag"] = ["netdns", "netrecovery"],
        ["netlatency"] = ["netprofiles"],
        ["netstability"] = ["netadapter", "netwifi"],
        ["netprofiles"] = ["netlatency"],
        ["netdns"] = ["netdiag"],
        ["netwifi"] = ["netstability"],
        ["netrecovery"] = ["history", "netdiag"],
        ["gpudebloat"] = ["nvidia", "devices"],
        ["nvidia"] = ["cat-gaming", "gpudebloat"],
        ["cat-gaming"] = ["nvidia", "netlatency"],
        ["cat-repair"] = ["winupdate", "backups"],
        ["bios"] = ["checker", "sysinfo"],
        ["checker"] = ["master", "backups"],
        ["verify"] = ["playbooks", "history"],
        ["master"] = ["profiles", "checker", "backups"],
        ["storage"] = ["diskhealth", "installed"],
        ["diskhealth"] = ["storage"],
        ["installed"] = ["startup", "storage"],
        ["tasks"] = ["startup", "services"],
        ["winupdate"] = ["cat-repair", "history"],
        ["playbooks"] = ["verify", "history"],
    };

    public static IEnumerable<NavArea> AllAreas => Areas.Append(Footer);

    /// <summary>Every built-in page, in sidebar order.</summary>
    public static IEnumerable<NavPage> AllPages => AllAreas.SelectMany(s => s.Pages);

    public static NavPage? Find(string key) => AllPages.FirstOrDefault(p => p.Key == key);

    public static NavGroup? GroupOf(NavArea area) => Groups.FirstOrDefault(g => g.Key == area.Group);

    public static NavArea? AreaOf(string key) => AllAreas.FirstOrDefault(s => s.Pages.Any(p => p.Key == key));
}
