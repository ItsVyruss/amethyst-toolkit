namespace Amethyst.Core.Navigation;

/// <summary>
/// One page. <see cref="Tab"/> is its short label in the area's tab strip (the title when null) and
/// <see cref="Keywords"/> are extra words global search matches (synonyms, old names).
/// </summary>
public sealed record NavPage(string Key, string Title, string Description, string Keywords = "", string? Tab = null)
{
    public string TabLabel => Tab ?? Title;
}

/// <summary>One sidebar entry. Its pages are shown as tabs; the first one opens by default.</summary>
/// <param name="Parent">The area it is nested under in the sidebar, or null for a primary section.</param>
/// <param name="Group">The caption the sidebar shows above the first section that has it; empty for none.</param>
public sealed record NavArea(string Key, string Title, string Icon, string Description, IReadOnlyList<NavPage> Pages, string? Parent = null, string Group = "");

/// <summary>
/// The app's information architecture: the primary sections under a few captions, the tweak categories nested under Tweaks, the pages in
/// each, and the pages in other areas that a page links to. The categories themselves come from
/// <see cref="Library.Taxonomy"/>. The window builds the sidebar and tabs from this, binding each
/// key to a page; app modules (one per definition file in the "app" group) are appended to the <see cref="Apps"/>
/// area at run time. Kept in Core, without UI types, so its consistency is unit-tested.
/// </summary>
public static class NavCatalog
{
    public const string Tweaks = "tweaks", Playbooks = "playbooks", Network = "network", Apps = "apps", Settings = "app";

    /// <summary>The page that lists a category's tweaks and tools.</summary>
    public static string CategoryPage(string category) => "cat-" + category;

    /// <summary>
    /// A tweak category as a sidebar area: its list first, then the pages for work a switch can't express. Title,
    /// icon and description come from the taxonomy, so they are written once.
    /// </summary>
    private static NavArea Category(string key, params NavPage[] pages)
    {
        var node = Library.Taxonomy.Find(key)!;
        var subcategories = string.Join(' ', node.SelfAndDescendants().Skip(1).Select(n => n.Title));
        return new(key, node.Title, node.Icon, node.Description,
            [new(CategoryPage(key), node.Title, node.Description, subcategories.ToLowerInvariant(), pages.Length == 0 ? null : "Settings"), .. pages], Tweaks);
    }

    public static IReadOnlyList<NavArea> Areas { get; } =
    [
        new("home", "Dashboard", "\uE80F", "This PC, what's applied and what still needs attention.",
        [
            new("dashboard", "Dashboard", "This PC, what's applied and what still needs attention.", "home overview status summary hardware"),
        ]),
        new("checker", "PC Checker", "\uE9D5", "Compares this PC with the playbook and documented values, and shows what is missing or set differently.",
        [
            new("checker", "PC Checker", "Compares this PC with the playbook and documented values, and shows what is missing or set differently.",
                "scan optimize score check verify health problems fix missing incorrect quality of life", "Results"),
            new("verify", "Playbook Verification", "Every playbook entry with what it should be, what this PC says, and what can't be told.",
                "playbook check applied verified entries report proof amethyst os", "Playbook entries"),
        ]),
        new("master", "Master Profile", "\uE73A", "One profile made from all the others, fitted to this PC's hardware.",
        [
            new("master", "Master Profile", "One profile made from all the others, fitted to this PC's hardware. Apply, inspect or restore it.",
                "amethyst master profile recommended everything best preset merge hardware restore"),
        ], Group: "Optimize"),
        new(Tweaks, "Tweaks", "\uE8F1", "Every Windows setting Amethyst offers, by category.",
        [
            new("optimization", "Tweaks Overview", "Every category, with what is applied and recommended in each.", "windows optimization tweaks categories browse", "Overview"),
            new("tweaks", "All Tweaks", "Every tweak, maintenance action and tool in one list, with filters and sorting.", "tweaks optimize registry windows list everything all tweaks", "All tweaks"),
            new("pending", "Pending Changes", "Recommended tweaks that aren't applied on this PC yet, and tweaks that need attention.", "todo recommended to do attention", "Pending"),
            new("applied", "Applied Tweaks", "Tweaks currently in place on this PC.", "done in place active", "Applied"),
            new("library", "Favorites and Collections", "Favorite settings, recently used ones and your own collections.", "favorite star bookmark collection recent my setup", "Favorites"),
        ], Group: "Optimize"),
        Category("system",
            new NavPage("startup", "Startup Apps", "Programs that start when you sign in.", "autostart autorun boot sign-in login startup"),
            new NavPage("winupdate", "Windows Update Status", "When Windows last checked and installed updates, what failed and why, and whether a restart is waiting.",
                "windows update history failed error code kb pending restart reboot paused", "Update status")),
        Category("performance"),
        Category("gaming"),
        // Pick a profile, fine-tune setting by setting, then undo. Measuring lives under Diagnostics.
        Category(Network,
            new NavPage("netprofiles", "Network Profiles", "Driver defaults, Maximum Stability or your own saved settings, previewed against this PC.",
                "network preset defaults balanced stability custom restore", "Profiles"),
            new NavPage("netdns", "DNS", "DNS servers per adapter, presets, the DNS cache and resolver comparison.",
                "network dns resolver name server cloudflare google quad9 opendns flush cache"),
            new NavPage("nettcp", "TCP/IP", "See TCP settings and put back Windows' defaults, check the MTU, and set IPv4/IPv6 and the network profile.",
                "network tcp ip ipv4 ipv6 mtu autotuning congestion netsh nagle"),
            new NavPage("netadapter", "Network Adapter", "RSS, RSC, interrupt moderation, offloads, buffers and power management for wired and wireless adapters.",
                "network nic driver offload interrupt moderation rss buffers", "Adapter"),
            new NavPage("netethernet", "Ethernet", "Speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet for wired adapters.",
                "network wired lan duplex flow control jumbo eee green"),
            new NavPage("netwifi", "Wi-Fi", "Signal, channel, band and supported standards; Wi-Fi-only adapter settings and wireless power saving.",
                "network wireless wlan wifi signal channel band roaming"),
            new NavPage("netadvanced", "Advanced Network Settings", "Every advanced property your network drivers expose.",
                "network driver advanced properties vendor", "Advanced"),
            new NavPage("netrecovery", "Reset and Recovery", "Network change history with undo, full restore, backup export and recovery commands.",
                "network reset winsock undo restore backup rollback recovery", "Recovery")),
        Category("services",
            new NavPage("services", "Windows Services", "Windows services: what each does, what needs it and how it starts.", "background service disable manual automatic spooler", "All services")),
        Category("cleanup",
            new NavPage("storage", "Storage and Disk Health", "Free space, what temporary files and caches take up, and what each disk reports about its health.",
                "disk space ssd hdd nvme smart health wear temperature temp files cache shader cache recycle bin cleanup analyzer full", "Storage"),
            new NavPage("installed", "Installed Apps", "Desktop programs on this PC with their size, version and publisher.", "programs software uninstall remove size publisher applications", "Installed apps"),
            new NavPage("tasks", "Scheduled Tasks", "What Windows and other programs run on a schedule.", "task scheduler schedule background automatic updater", "Scheduled tasks")),
        Category("privacy"),
        Category("power",
            new NavPage("power", "Power Plans", "Power plans and processor limits.", "high performance balanced power saver cpu processor state")),
        Category("devices"),
        Category("features",
            new NavPage("features", "Feature Status", "Whether virtualization, VBS, Hyper-V, WSL, Sandbox and optional components are on.",
                "windows features virtualization vbs hvci hyper-v wsl sandbox memory integrity core isolation optional component")),
        Category("repair"),
        // One page per supported app. App modules are added when the window opens.
        Category(Apps),
        // Whole-system packages, not single settings: they have their own section, apart from the tweaks.
        new(Playbooks, "Playbooks", "\uE7B8", "Whole-system Windows playbooks (.apbx), such as Amethyst OS. Separate from the tweaks.",
        [
            new("playbooks", "Playbooks", "Import, apply, check and roll back AME Windows playbooks (.apbx), such as Amethyst OS.",
                "debloat playbook playbooks apbx ame wizard amethyst os import"),
        ], Group: "Optimize"),
        new("profiles", "Profiles", "\uE8FD", "Named sets of Windows tweaks: built-in, your own, import and export.",
        [
            new("profiles", "Profiles", "Built-in and saved sets of Windows tweaks. Each is previewed before it is applied.",
                "preset gaming productivity low background default custom import export"),
        ], Group: "Optimize"),
        new("graphics", "Graphics", "\uE7F4", "NVIDIA driver profiles, and what the graphics driver installs besides itself.",
        [
            new("nvidia", "NVIDIA Profiles", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.",
                "nvidia profile inspector nip gpu graphics driver settings"),
            new("gpudebloat", "GPU Driver Debloat", "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.",
                "gpu graphics driver drivers nvidia amd clean install debloat telemetry", "GPU driver debloat"),
        ], Group: "Hardware"),
        new("firmware", "BIOS", "\uE950", "Motherboard settings: check them against documented values, back them up and change them.",
        [
            new("bios", "BIOS Settings", "Check, read, back up and change BIOS settings through AMI's SCEWIN.",
                "bios uefi scewin nvram ami firmware motherboard cpu memory auto check optimize", "BIOS"),
        ], Group: "Hardware"),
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
        ], Group: "Tools"),
        new("monitoring", "Monitoring", "\uE9D2", "Live use of this PC, read only while the page is open.",
        [
            new("monitor", "Resource Monitor", "Processor, GPU, memory, video memory, disk and network use while this page is open.", "live cpu gpu ram vram disk network usage graph history performance", "Resources"),
            new("processes", "Processes", "What is running, with its processor and memory use.", "task manager running programs background cpu ram memory"),
        ], Group: "Tools"),
        new("diagnostics", "Diagnostics", "\uE9D9", "Measurements and details, run only when you ask.",
        [
            new("sysinfo", "System Information", "Hardware and Windows details.", "hardware specs cpu gpu memory ram motherboard windows version build", "System"),
            new("devices", "Devices and Drivers", "Connected devices with their driver version, date and maker, and any problem Windows reports.", "hardware driver usb bluetooth audio printer hid device manager", "Devices"),
            new("compare", "Before and After", "Measure this PC before and after a change and compare the two.", "benchmark snapshot compare report performance measure export"),
            new("netdiag", "Network Diagnostics", "Interfaces, drivers, addresses and DNS at a glance; tests that find whether a problem is the adapter, router, DNS or ISP.",
                "network troubleshoot internet connection adapter router isp test", "Network"),
            new("netlatency", "Latency and Responsiveness", "Measure latency, jitter, packet loss and latency under load (bufferbloat).",
                "network ping jitter packet loss bufferbloat lag speed test", "Latency"),
            new("netstability", "Network Stability", "Power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.",
                "network disconnect drops errors dhcp unstable", "Stability"),
        ], Group: "Tools"),
        new("recovery", "Backups and History", "\uE81C", "Undo what Amethyst changed, and see when it changed it.",
        [
            new("backups", "Backups", "The original values Amethyst saved. Roll back one change or many, export and import.", "restore undo rollback original export import"),
            new("history", "History & Rollback", "Everything Amethyst changed, and rollback for playbook runs.", "log undo revert changes activity", "History"),
        ], Group: "Manage"),
    ];

    /// <summary>Pinned to the bottom of the sidebar.</summary>
    public static NavArea Footer { get; } = new(Settings, "Settings", "\uE713", "App settings, updates and version.",
    [
        new("settings", "Settings", "Launch checks, restore points and the data folder.", "preferences options restore point data folder logs", "General"),
        new("updates", "Updates", "Check for and install Amethyst Toolkit updates from GitHub.", "update upgrade version release github"),
        new("about", "About", "Version, license, privacy and links.", "license privacy version credits"),
    ]);

    /// <summary>
    /// Pages in other areas a page's header links to: next steps and the pages people confuse it with. Pages in the
    /// same area are one click away in the tabs, so they aren't repeated here.
    /// </summary>
    public static IReadOnlyDictionary<string, string[]> Related { get; } = new Dictionary<string, string[]>
    {
        ["sysinfo"] = ["storage", "features"],
        ["devices"] = ["cat-devices", "gpudebloat"],
        ["history"] = ["netrecovery", "playbooks"],
        ["applied"] = ["backups", "profiles"],
        ["profiles"] = ["master", "backups", "compare"],
        ["backups"] = ["netrecovery", "nvidia"],
        ["services"] = ["backups", "processes"],
        ["compare"] = ["benchcompare", "profiles", "monitor"],
        ["bench"] = ["compare", "monitor"],
        ["benchcompare"] = ["profiles", "compare"],
        ["benchstorage"] = ["storage"],
        ["benchgaming"] = ["nvidia"],
        ["benchsystem"] = ["netlatency"],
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
        ["gpudebloat"] = ["devices"],
        ["bios"] = ["checker", "sysinfo"],
        ["checker"] = ["master", "backups"],
        ["verify"] = ["playbooks", "history"],
        ["master"] = ["profiles", "checker", "backups"],
        ["storage"] = ["sysinfo"],
        ["installed"] = ["startup"],
        ["tasks"] = ["startup", "services"],
        ["winupdate"] = ["cat-repair", "history"],
        ["playbooks"] = ["verify", "history"],
    };

    public static IEnumerable<NavArea> AllAreas => Areas.Append(Footer);

    /// <summary>The primary sections, Settings last.</summary>
    public static IEnumerable<NavArea> Primary => AllAreas.Where(a => a.Parent == null);

    /// <summary>Every built-in page, in sidebar order.</summary>
    public static IEnumerable<NavPage> AllPages => AllAreas.SelectMany(s => s.Pages);

    public static NavPage? Find(string key) => AllPages.FirstOrDefault(p => p.Key == key);

    public static NavArea? AreaOf(string key) => AllAreas.FirstOrDefault(s => s.Pages.Any(p => p.Key == key));
}
