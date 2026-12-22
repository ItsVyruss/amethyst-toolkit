namespace Amethyst.Core.Library;

/// <summary>A category or subcategory. <see cref="Path"/> is its full key, e.g. "performance/gpu/graphics".</summary>
public sealed record TaxonomyNode(string Path, string Title, string Description, string Icon, IReadOnlyList<TaxonomyNode> Children)
{
    public IEnumerable<TaxonomyNode> SelfAndDescendants() => Children.SelectMany(c => c.SelfAndDescendants()).Prepend(this);
}

/// <summary>
/// The one definition of where things live in the Playbook: main categories and their subcategories. Tweaks and tools
/// name a path from here; the sidebar, the category pages, search, filters and the categorizer all read this tree, so
/// a subcategory is added in one place. Paths may be renamed freely: backups, profiles and history use tweak ids.
/// </summary>
public static class Taxonomy
{
    public const string Unsorted = "unsorted";

    public static IReadOnlyList<TaxonomyNode> Categories { get; } =
    [
        Category("system", "System", "\uE770", "How Windows itself behaves: Explorer, taskbar, notifications, search and updates.",
            Sub("explorer", "File Explorer"), Sub("taskbar", "Taskbar and appearance"), Sub("notifications", "Notifications and suggestions"), Sub("search", "Search and indexing"),
            Sub("updates", "Windows Update"), Sub("startup", "Startup"), Sub("background", "Background applications"), Sub("configuration", "Windows configuration")),
        Category("performance", "Performance", "\uE9F5", "Processor, graphics, memory, storage and interface responsiveness.",
            Sub("interface", "Interface responsiveness"),
            Sub("cpu", "CPU", Sub("scheduling", "Scheduling"), Sub("core", "Core configuration"), Sub("power-states", "Power states"), Sub("diagnostics", "CPU diagnostics")),
            Sub("gpu", "GPU", Sub("graphics", "Windows graphics settings"), Sub("driver", "Driver and profiles"), Sub("diagnostics", "GPU diagnostics")),
            Sub("memory", "Memory", Sub("virtual", "Virtual memory"), Sub("diagnostics", "Memory diagnostics")),
            Sub("storage", "Storage", Sub("drives", "SSD and HDD optimization"), Sub("diagnostics", "Storage diagnostics")),
            Sub("background", "Background activity")),
        Category("gaming", "Gaming", "\uE7FC", "Windows gaming settings, input, graphics and profiles for games.",
            Sub("windows", "Windows gaming settings"), Sub("capture", "Game DVR and capture"), Sub("fullscreen", "Fullscreen optimizations"), Sub("graphics", "HAGS and VRR"),
            Sub("input", "Mouse and keyboard"), Sub("scheduling", "CPU scheduling"), Sub("per-game", "Per-game configurations"), Sub("profiles", "Gaming profiles")),
        Category("network", "Network", "\uE968", "DNS, TCP/IP, adapters, latency, diagnostics and repair.",
            Sub("profiles", "Network profiles"), Sub("adapter", "Adapter settings"), Sub("tcpip", "TCP/IP"), Sub("dns", "DNS and name resolution"), Sub("ethernet", "Ethernet"), Sub("wifi", "Wi-Fi"),
            Sub("latency", "Latency"), Sub("diagnostics", "Diagnostics"), Sub("repair", "Repair")),
        Category("services", "Services", "\uE9F9", "Windows services: what each does, what needs it and how it starts.",
            Sub("windows", "Windows services"), Sub("application", "Application services"), Sub("hardware", "Hardware-related services")),
        Category("cleanup", "Cleanup", "\uE74D", "Free disk space and remove what you don't use.",
            Sub("temp", "Temporary files"), Sub("cache", "Caches"), Sub("storage", "Storage cleanup"), Sub("apps", "Installed and Store apps"), Sub("startup", "Startup applications"), Sub("tasks", "Scheduled tasks")),
        Category("privacy", "Privacy", "\uE72E", "Limit what Windows collects and shares. Nothing here touches Microsoft Defender or Windows Security.",
            Sub("diagnostic-data", "Diagnostic data"), Sub("advertising", "Advertising and suggestions"), Sub("activity", "Activity history"), Sub("input", "Typing and speech"), Sub("permissions", "App and website access")),
        Category("power", "Power", "\uE945", "Power plans, processor limits, sleep and device power saving.",
            Sub("plans", "Power plans"), Sub("cpu", "CPU power settings"), Sub("sleep", "Sleep"), Sub("usb", "USB power"), Sub("pcie", "PCIe power management")),
        Category("devices", "Devices", "\uE772", "USB, Bluetooth, audio, printers and other hardware.",
            Sub("inspection", "Hardware inspection"), Sub("usb", "USB and removable drives"), Sub("bluetooth", "Bluetooth"), Sub("audio", "Audio"), Sub("printers", "Printers"), Sub("hid", "Mouse, keyboard and controllers"), Sub("network", "Network adapters")),
        Category("features", "Windows Features", "\uE74C", "Virtualization, WSL, Windows Sandbox and optional components.",
            Sub("virtualization", "Virtualization"), Sub("components", "Optional components")),
        Category("repair", "Repair", "\uE90F", "Repair Windows files, the network and Windows Update, and put settings back.",
            Sub("system-files", "System files (SFC and DISM)"), Sub("network", "Network repair"), Sub("update", "Windows Update repair"), Sub("diagnostics", "System diagnostics"), Sub("restore", "Configuration restoration")),
        Category("apps", "Apps", "\uE71D", "Settings for supported apps, and imported Windows playbooks (.apbx).",
            Sub("brave", "Brave Browser", Sub("privacy", "Privacy and reporting"), Sub("features", "Browser features"), Sub("background", "Background activity")), Sub("apbx", "Imported playbooks")),
    ];

    /// <summary>Where items nobody has placed wait for review. Shown only when something is in it; a release never ships with one.</summary>
    public static TaxonomyNode UnsortedNode { get; } = new(Unsorted, "Unsorted", "Settings that still have to be sorted into a category.", "\uE9CE", []);

    private static readonly Dictionary<string, TaxonomyNode> ByPath =
        Categories.Append(UnsortedNode).SelectMany(c => c.SelfAndDescendants()).ToDictionary(n => n.Path);

    public static TaxonomyNode? Find(string? path) => path == null ? null : ByPath.GetValueOrDefault(path);

    /// <summary>The main category's key: "performance" for "performance/gpu/graphics".</summary>
    public static string Root(string path) => path.Split('/', 2)[0];

    /// <summary>Whether <paramref name="path"/> is <paramref name="ancestor"/> or lies inside it.</summary>
    public static bool Within(string path, string ancestor) =>
        path.Length == ancestor.Length ? path == ancestor : path.Length > ancestor.Length && path[ancestor.Length] == '/' && path.StartsWith(ancestor, StringComparison.Ordinal);

    /// <summary>Titles from the main category down: "Performance › GPU › Driver and profiles".</summary>
    public static string Breadcrumb(string path, bool includeRoot = true)
    {
        var titles = new List<string>();
        for (var i = path.IndexOf('/'); ; i = path.IndexOf('/', i + 1))
        {
            var part = i < 0 ? path : path[..i];
            titles.Add(ByPath.TryGetValue(part, out var n) ? n.Title : part);
            if (i < 0) break;
        }
        return string.Join(" › ", includeRoot || titles.Count == 1 ? titles : titles.Skip(1));
    }

    private sealed record Draft(string Key, string Title, Draft[] Children);

    private static Draft Sub(string key, string title, params Draft[] children) => new(key, title, children);

    private static TaxonomyNode Category(string key, string title, string icon, string description, params Draft[] children) =>
        new(key, title, description, icon, children.Select(c => Build(key, c)).ToList());

    private static TaxonomyNode Build(string parent, Draft d)
    {
        var path = $"{parent}/{d.Key}";
        return new(path, d.Title, "", "", d.Children.Select(c => Build(path, c)).ToList());
    }
}
