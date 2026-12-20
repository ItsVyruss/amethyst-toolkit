namespace Amethyst.Core.Navigation;

/// <summary>One sidebar page. <see cref="Keywords"/> are extra words global search matches (synonyms, old names).</summary>
public sealed record NavPage(string Key, string Title, string Icon, string Description, string Keywords = "");

/// <summary>A sidebar group: a header and its pages, in the order they are shown.</summary>
public sealed record NavSection(string Header, IReadOnlyList<NavPage> Pages);

/// <summary>
/// The app's information architecture: every built-in page, the sidebar group it belongs to, its order, title,
/// icon, description and the related pages its header links to. The window builds the sidebar from this, binding
/// each key to a page; app modules (one per definition file in the "app" group) are appended to
/// <see cref="AppsSection"/> at run time. Kept in Core, without UI types, so its consistency is unit-tested.
/// </summary>
public static class NavCatalog
{
    public const string Overview = "OVERVIEW", Windows = "WINDOWS", Network = "NETWORK", Hardware = "HARDWARE", AppsSection = "DEBLOAT & APPS";

    public static IReadOnlyList<NavSection> Sections { get; } =
    [
        new(Overview,
        [
            new("dashboard", "Dashboard", "\uE80F", "What's applied on this PC and what still needs attention.", "home overview status summary"),
            new("sysinfo", "System Information", "\uE7F8", "Hardware and Windows details.", "hardware specs cpu gpu memory ram motherboard windows version build"),
            new("history", "History & Rollback", "\uE81C", "Everything Amethyst changed, and rollback for playbook runs.", "log undo revert changes activity"),
        ]),
        // What to change in Windows itself: browse every tweak, then the two filtered views, then the other system settings.
        new(Windows,
        [
            new("optimization", "Tweaks", "\uE9F5", "Privacy, performance, gaming, network, Explorer and update settings, maintenance actions and app settings.",
                "optimization optimize registry windows privacy performance gaming explorer update maintenance cleanup"),
            new("pending", "Pending Changes", "\uE7C1", "Recommended tweaks that aren't applied on this PC yet, and tweaks that need attention.", "todo recommended to do attention"),
            new("applied", "Applied Tweaks", "\uE73E", "Tweaks currently in place on this PC.", "done in place active"),
            new("startup", "Startup Apps", "\uE7E8", "Programs that start when you sign in.", "autostart autorun boot sign-in login"),
            new("power", "Power Plans", "\uE945", "Power plans and processor limits.", "ultimate high performance balanced cpu processor state"),
        ]),
        // Check, then fix in one step, then fine-tune setting by setting, then undo.
        new(Network,
        [
            new("netdiag", "Network Diagnostics", "\uE9D9", "Interfaces, drivers, addresses and DNS at a glance; tests that find whether a problem is the adapter, router, DNS or ISP.",
                "network troubleshoot internet connection adapter router isp test"),
            new("netlatency", "Latency and Responsiveness", "\uEC4A", "Measure latency, jitter, packet loss and latency under load (bufferbloat).",
                "network ping jitter packet loss bufferbloat lag speed test"),
            new("netstability", "Network Stability", "\uE930", "Power management, link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.",
                "network disconnect drops errors dhcp unstable"),
            new("netprofiles", "Network Profiles", "\uE9E9", "Balanced, Low Latency, Maximum Throughput, Maximum Stability and Custom, previewed against this PC.",
                "network preset gaming low latency throughput one click"),
            new("netdns", "DNS", "\uE721", "DNS servers per adapter, presets, tests and resolver comparison.",
                "network dns resolver name server cloudflare google quad9 opendns flush cache"),
            new("nettcp", "TCP/IP", "\uEC05", "Auto-tuning, ECN, congestion control, RSS/RSC, MTU, IPv4/IPv6 and network profile.",
                "network tcp ip ipv4 ipv6 mtu autotuning congestion netsh nagle"),
            new("netadapter", "Network Adapter", "\uE968", "RSS, RSC, interrupt moderation, offloads, buffers and power management for wired and wireless adapters.",
                "network nic driver offload interrupt moderation rss buffers"),
            new("netethernet", "Ethernet", "\uE839", "Speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet for wired adapters.",
                "network wired lan duplex flow control jumbo eee green"),
            new("netwifi", "Wi-Fi", "\uE701", "Signal, channel, band and supported standards; Wi-Fi-only adapter settings and wireless power saving.",
                "network wireless wlan wifi signal channel band roaming"),
            new("netadvanced", "Advanced Network Settings", "\uE943", "Every advanced property your network drivers expose.",
                "network driver advanced properties vendor"),
            new("netrecovery", "Reset and Recovery", "\uE777", "Network change history with undo, full restore, backup export and recovery commands.",
                "network reset winsock undo restore backup rollback recovery"),
        ]),
        // Graphics and firmware.
        new(Hardware,
        [
            new("nvidia", "NVIDIA Profiles", "\uE7F4", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.",
                "nvidia profile inspector nip gpu graphics driver settings"),
            new("gpudebloat", "GPU Driver Debloat", "\uE90F", "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.",
                "gpu graphics driver nvidia amd clean install debloat telemetry"),
            new("bios", "BIOS Settings", "\uE950", "Read, back up and change BIOS settings through AMI's SCEWIN.",
                "bios uefi scewin nvram ami firmware motherboard"),
        ]),
        // Removing what you don't want: whole-system playbooks first, then one page per supported app.
        new(AppsSection,
        [
            new("playbooks", "Playbooks", "\uE8F1", "Import, apply, check and roll back AME Windows debloat playbooks (.apbx).",
                "debloat playbook apbx ame wizard amethyst os"),
        ]),
    ];

    /// <summary>Pinned to the bottom of the sidebar.</summary>
    public static IReadOnlyList<NavPage> Footer { get; } =
    [
        new("settings", "Settings", "\uE713", "Launch checks, restore points and the data folder.", "preferences options restore point data folder logs"),
        new("updates", "Updates", "\uE895", "Check for and install Amethyst Toolkit updates from GitHub.", "update upgrade version release github"),
        new("about", "About", "\uE946", "Version, license, privacy and links.", "license privacy version credits"),
    ];

    /// <summary>The icon app-module pages use unless <see cref="AppIcons"/> names one.</summary>
    public const string DefaultAppIcon = "\uE71D";

    /// <summary>Icons for app modules, by definition id.</summary>
    public static IReadOnlyDictionary<string, string> AppIcons { get; } = new Dictionary<string, string> { ["brave"] = "\uE774" };

    /// <summary>Pages a page's header links to: next steps and the pages people confuse it with. At most three each.</summary>
    public static IReadOnlyDictionary<string, string[]> Related { get; } = new Dictionary<string, string[]>
    {
        ["sysinfo"] = ["netdiag", "power"],
        ["history"] = ["netrecovery", "playbooks", "applied"],
        ["optimization"] = ["pending", "applied", "netprofiles"],
        ["pending"] = ["optimization", "applied"],
        ["applied"] = ["pending", "history"],
        ["startup"] = ["optimization", "power"],
        ["power"] = ["startup", "netstability"],
        ["netdiag"] = ["netlatency", "netstability", "netdns"],
        ["netlatency"] = ["netdiag", "netprofiles"],
        ["netstability"] = ["netdiag", "netadapter", "netwifi"],
        ["netprofiles"] = ["netlatency", "netrecovery"],
        ["netdns"] = ["netdiag", "netlatency"],
        ["nettcp"] = ["netadapter", "netprofiles"],
        ["netadapter"] = ["netethernet", "netwifi", "netadvanced"],
        ["netethernet"] = ["netadapter", "netadvanced"],
        ["netwifi"] = ["netadapter", "netstability"],
        ["netadvanced"] = ["netadapter", "netrecovery"],
        ["netrecovery"] = ["history", "netprofiles"],
        ["nvidia"] = ["gpudebloat"],
        ["gpudebloat"] = ["nvidia", "playbooks"],
        ["bios"] = ["sysinfo"],
        ["playbooks"] = ["history", "gpudebloat"],
    };

    /// <summary>Every built-in page, sections first, then the footer.</summary>
    public static IEnumerable<NavPage> AllPages => Sections.SelectMany(s => s.Pages).Concat(Footer);

    public static NavPage? Find(string key) => AllPages.FirstOrDefault(p => p.Key == key);

    /// <summary>The header of the group a page sits in, or null for footer pages.</summary>
    public static string? SectionOf(string key) => Sections.FirstOrDefault(s => s.Pages.Any(p => p.Key == key))?.Header;
}
