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
public sealed record NavArea(string Key, string Title, string Icon, string Description, IReadOnlyList<NavPage> Pages);

/// <summary>
/// The app's information architecture: the sidebar areas, the pages in each, their order, titles and descriptions,
/// and the pages in other areas that a page links to. The window builds the sidebar and tabs from this, binding each
/// key to a page; app modules (one per definition file in the "app" group) are appended to the <see cref="Apps"/>
/// area at run time. Kept in Core, without UI types, so its consistency is unit-tested.
/// </summary>
public static class NavCatalog
{
    public const string Windows = "windows", Network = "network", Apps = "apps", Settings = "app";

    public static IReadOnlyList<NavArea> Areas { get; } =
    [
        new("home", "Dashboard", "\uE80F", "What's applied on this PC and what still needs attention.",
        [
            new("dashboard", "Dashboard", "What's applied on this PC and what still needs attention.", "home overview status summary"),
        ]),
        new(Windows, "Windows Optimization", "\uE9F5", "Privacy, performance, gaming, Explorer, update and security settings.",
        [
            new("optimization", "Windows Optimization", "Privacy, performance, gaming, network, Explorer and update settings, maintenance actions and app settings.",
                "tweaks optimize registry windows privacy performance gaming explorer update maintenance cleanup", "All tweaks"),
            new("pending", "Pending Changes", "Recommended tweaks that aren't applied on this PC yet, and tweaks that need attention.", "todo recommended to do attention", "Pending"),
            new("applied", "Applied Tweaks", "Tweaks currently in place on this PC.", "done in place active", "Applied"),
        ]),
        // Pick a profile, fine-tune setting by setting, then undo. Measuring lives under Diagnostics.
        new(Network, "Network Optimization", "\uE968", "DNS, TCP/IP and network adapter settings.",
        [
            new("netprofiles", "Network Profiles", "Balanced, Low Latency, Maximum Throughput, Maximum Stability and Custom, previewed against this PC.",
                "network preset gaming low latency throughput one click", "Profiles"),
            new("netdns", "DNS", "DNS servers per adapter, presets, the DNS cache and resolver comparison.",
                "network dns resolver name server cloudflare google quad9 opendns flush cache"),
            new("nettcp", "TCP/IP", "Auto-tuning, ECN, congestion control, RSS/RSC, MTU, IPv4/IPv6 and network profile.",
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
        ]),
        new("gpu", "GPU and Drivers", "\uE7F4", "NVIDIA driver profiles, and driver clean-up for NVIDIA and AMD.",
        [
            new("nvidia", "NVIDIA Profiles", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.",
                "nvidia profile inspector nip gpu graphics driver settings"),
            new("gpudebloat", "GPU Driver Debloat", "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.",
                "gpu graphics driver nvidia amd clean install debloat telemetry", "Driver debloat"),
        ]),
        new("services", "Services and Startup", "\uE7E8", "Services and the programs that start by themselves.",
        [
            new("services", "Services", "Windows services: what each does, what needs it and how it starts.", "background service disable manual automatic spooler"),
            new("startup", "Startup Apps", "Programs that start when you sign in.", "autostart autorun boot sign-in login"),
        ]),
        new("system", "System Configuration", "\uE950", "Power plans and firmware settings.",
        [
            new("power", "Power Plans", "Power plans and processor limits.", "ultimate high performance balanced cpu processor state"),
            new("bios", "BIOS Settings", "Read, back up and change BIOS settings through AMI's SCEWIN.",
                "bios uefi scewin nvram ami firmware motherboard"),
        ]),
        // Removing what you don't want: whole-system playbooks first, then one page per supported app.
        new(Apps, "Playbooks and Apps", "\uE8F1", "Windows debloat playbooks and settings for supported apps.",
        [
            new("playbooks", "Playbooks", "Import, apply, check and roll back AME Windows debloat playbooks (.apbx).",
                "debloat playbook apbx ame wizard amethyst os"),
        ]),
        new("diagnostics", "Diagnostics", "\uE9D9", "Measurements and details, run only when you ask.",
        [
            new("sysinfo", "System Information", "Hardware and Windows details.", "hardware specs cpu gpu memory ram motherboard windows version build", "System"),
            new("compare", "Before and After", "Measure this PC before and after a change and compare the two.", "benchmark snapshot compare report performance measure export"),
            new("netdiag", "Network Diagnostics", "Interfaces, drivers, addresses and DNS at a glance; tests that find whether a problem is the adapter, router, DNS or ISP.",
                "network troubleshoot internet connection adapter router isp test", "Network"),
            new("netlatency", "Latency and Responsiveness", "Measure latency, jitter, packet loss and latency under load (bufferbloat).",
                "network ping jitter packet loss bufferbloat lag speed test", "Latency"),
            new("netstability", "Network Stability", "Power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.",
                "network disconnect drops errors dhcp unstable", "Stability"),
        ]),
        new("profiles", "Profiles", "\uE8FD", "Named sets of Windows tweaks: built-in, your own, import and export.",
        [
            new("profiles", "Profiles", "Built-in and saved sets of Windows tweaks. Each is previewed before it is applied.",
                "preset gaming productivity low background default custom import export"),
        ]),
        new("recovery", "Backups and Rollback", "\uE81C", "Undo what Amethyst changed.",
        [
            new("backups", "Backups", "The original values Amethyst saved. Roll back one change or many, export and import.", "restore undo rollback original export import"),
            new("history", "History & Rollback", "Everything Amethyst changed, and rollback for playbook runs.", "log undo revert changes activity", "History"),
        ]),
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
        ["sysinfo"] = ["power"],
        ["history"] = ["netrecovery", "playbooks"],
        ["applied"] = ["backups", "profiles"],
        ["profiles"] = ["backups", "compare"],
        ["backups"] = ["netrecovery", "nvidia"],
        ["services"] = ["backups"],
        ["compare"] = ["profiles"],
        ["startup"] = ["optimization"],
        ["power"] = ["startup"],
        ["netdiag"] = ["netdns", "netrecovery"],
        ["netlatency"] = ["netprofiles"],
        ["netstability"] = ["netadapter", "netwifi"],
        ["netprofiles"] = ["netlatency"],
        ["netdns"] = ["netdiag"],
        ["netwifi"] = ["netstability"],
        ["netrecovery"] = ["history", "netdiag"],
        ["gpudebloat"] = ["playbooks"],
        ["bios"] = ["sysinfo"],
        ["playbooks"] = ["history"],
    };

    public static IEnumerable<NavArea> AllAreas => Areas.Append(Footer);

    /// <summary>Every built-in page, in sidebar order.</summary>
    public static IEnumerable<NavPage> AllPages => AllAreas.SelectMany(s => s.Pages);

    public static NavPage? Find(string key) => AllPages.FirstOrDefault(p => p.Key == key);

    public static NavArea? AreaOf(string key) => AllAreas.FirstOrDefault(s => s.Pages.Any(p => p.Key == key));
}
