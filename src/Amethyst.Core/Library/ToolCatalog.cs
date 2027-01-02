using Amethyst.Core.Power;

namespace Amethyst.Core.Library;

public enum ToolKind
{
    /// <summary>A page in Amethyst.</summary>
    Page,
    /// <summary>A page in Windows Settings.</summary>
    WindowsSettings,
    /// <summary>A program that comes with Windows.</summary>
    WindowsTool,
}

/// <summary>
/// Something that is opened rather than switched on or off: a page in Amethyst, a Windows Settings page or a Windows
/// tool. It has a place and tags like a tweak, so it is found the same way. Opening one changes nothing.
/// <see cref="Args"/> are a program's arguments, or the filter an Amethyst page opens with.
/// </summary>
public sealed record Tool(string Id, string Name, string Description, ToolKind Kind, string Target, string Place, string[] Tags, string? Args = null, string[]? Also = null, string? Requires = null)
{
    public string KindLabel => Kind switch { ToolKind.Page => "Amethyst", ToolKind.WindowsSettings => "Windows Settings", _ => "Windows tool" };
}

/// <summary>
/// Every tool, defined once. Settings that Windows already offers a proper page for are linked, not copied: there is
/// nothing to gain from writing the same registry value behind its back.
/// </summary>
public static class ToolCatalog
{
    public static IReadOnlyList<Tool> All { get; } =
    [
        // ---- System
        Settings("explorer-options", "Folder options", "Explorer's own options: single click, hidden files, thumbnails and privacy.", "control.exe", "system/explorer", ["Appearance"], "folders"),
        Settings("taskbar", "Taskbar settings", "Taskbar items, tray icons, alignment and hiding.", "ms-settings:taskbar", "system/taskbar", ["Appearance"]),
        Settings("start-menu", "Start menu settings", "Layout, recent items and recommendations in Start.", "ms-settings:personalization-start", "system/taskbar", ["Appearance"]),
        Settings("colors", "Colors and transparency", "Light or dark mode, accent color and transparency.", "ms-settings:colors", "system/appearance", ["Appearance"]),
        Settings("notifications", "Notifications and Do not disturb", "Which apps may notify you, and when Windows stays quiet.", "ms-settings:notifications", "system/notifications", ["Notifications"], also: ["gaming/windows"]),
        Settings("search-windows", "Searching Windows", "Which folders are indexed, and whether the indexer respects power mode.", "ms-settings:cortana-windowssearch", "system/search", ["Search", "Background"]),
        Settings("search-permissions", "Search permissions", "SafeSearch, cloud content and search history.", "ms-settings:search-permissions", "system/search", ["Search", "Privacy"], also: ["privacy/activity"]),
        Settings("windows-update", "Windows Update", "Check for updates, pause them and see what was installed.", "ms-settings:windowsupdate", "system/updates", ["Updates"], also: ["repair/update"]),
        Page("startup-apps", "Startup Apps", "Turn programs that start at sign-in on or off, the way Task Manager does.", "startup", "system/startup", ["Startup", "Background"], also: ["cleanup/startup"]),
        Settings("startup-store-apps", "Store app startup", "Startup switches for Store apps, which manage their own.", "ms-settings:startupapps", "system/startup", ["Startup", "Background"], also: ["cleanup/startup"]),
        Page("processes", "Running processes", "What is running now, with its memory and processor use.", "processes", "system/background", ["Background", "CPU", "RAM", "Diagnostics"]),
        Settings("default-apps", "Default apps", "Which app opens each file type and link.", "ms-settings:defaultapps", "system/configuration", ["Browser"]),
        Settings("multitasking", "Multitasking", "Snap layouts, Alt+Tab contents and virtual desktops.", "ms-settings:multitasking", "system/configuration", ["Appearance"]),
        WinTool("system-properties", "System Properties", "Computer name, performance options, System Protection and environment variables.", "SystemPropertiesAdvanced.exe", "system/configuration", ["Advanced"]),

        WinTool("computer-management", "Computer Management", "Disks, users, shared folders, events and services in one window.", "compmgmt.msc", "system/configuration", ["Advanced"]),
        WinTool("registry-editor", "Registry Editor", "Windows' settings database. A wrong change can stop Windows from working; export a key before editing it.", "regedt32.exe", "system/configuration", ["Advanced"]),
        Page("update-status", "Windows Update status", "Last check and installation, failed updates with what their error means, and pending restarts.", "winupdate", "system/updates", ["Updates", "Diagnostics"], also: ["repair/update"]),

        // ---- Graphics and hardware
        WinTool("visual-effects", "Visual effects", "Every Windows animation and shadow, one by one.", "SystemPropertiesPerformance.exe", "system/appearance", ["Appearance"]),
        Page("bios-cpu", "BIOS processor settings", "Core, boost and C-state settings live in firmware. Read, back up and change them through AMI's SCEWIN.", "bios", "performance/cpu/core", ["CPU", "Motherboard", "Advanced"], also: ["performance/memory"]),
        Page("processor-limits", "Processor limits", "Minimum and maximum processor state for the active power plan.", "power", "power/cpu", ["CPU", "Power saving"], also: ["performance/cpu/power-states"]),
        Page("monitor-cpu", "Processor use", "Live processor use while the page is open.", "monitor", "performance/cpu/diagnostics", ["CPU", "Diagnostics"]),
        Settings("graphics-settings", "Graphics settings", "Per-app GPU choice, hardware-accelerated GPU scheduling, variable refresh rate and optimizations for windowed games.", "ms-settings:display-advancedgraphics", "performance/gpu/graphics", ["GPU", "Gaming"], also: ["gaming/graphics", "gaming/per-game"]),
        Page("nvidia-profiles", "NVIDIA Profiles", "NVIDIA driver profiles (.nip): apply, compare, back up and restore.", "nvidia", "performance/gpu/driver", ["GPU", "NVIDIA", "Gaming"], also: ["gaming/profiles", "gaming/per-game"], requires: "nvidia"),
        Page("gsync-vrr", "G-SYNC & VRR", "NVIDIA's variable refresh settings: frame doubling, smoothing, flicker and tearing.", "gsync", "performance/gpu/driver", ["GPU", "NVIDIA", "Gaming", "Advanced"], also: ["gaming/graphics"], requires: "nvidia"),
        Page("driver-debloat", "GPU Driver Debloat", "Remove optional NVIDIA and AMD driver software, or install a fresh driver without it.", "gpudebloat", "performance/gpu/driver", ["GPU", "NVIDIA", "AMD", "Background"]),
        Page("driver-center", "Driver Center", "The installed graphics driver, NVIDIA's releases for this PC, installing one and rolling back.", "drivercenter", "performance/gpu/driver", ["GPU", "NVIDIA"]),
        Page("driver-builder", "NVIDIA Driver Builder", "Make a driver package with only the parts you choose, from NVIDIA's own installer.", "driverbuilder", "performance/gpu/driver", ["GPU", "NVIDIA"]),
        Page("monitor-gpu", "GPU and video memory use", "Live GPU and video memory use while the page is open.", "monitor", "performance/gpu/diagnostics", ["GPU", "Diagnostics"]),
        WinTool("dxdiag", "DirectX Diagnostic Tool", "Display, driver and DirectX details, and a report you can save.", "dxdiag.exe", "performance/gpu/diagnostics", ["GPU", "Audio", "Diagnostics"]),
        WinTool("virtual-memory", "Virtual memory", "The page file, in Performance Options > Advanced. Letting Windows manage it is right for almost every PC.", "SystemPropertiesPerformance.exe", "performance/memory/virtual", ["RAM"]),
        Page("monitor-memory", "Memory use", "Live memory use, and which processes hold it.", "processes", "performance/memory/diagnostics", ["RAM", "Diagnostics"]),
        WinTool("memory-diagnostic", "Windows Memory Diagnostic", "Tests your RAM for faults. It asks before restarting, and the test runs outside Windows.", "mdsched.exe", "performance/memory/diagnostics", ["RAM", "Diagnostics", "Repair"], also: ["repair/diagnostics"]),
        WinTool("optimize-drives", "Optimize Drives", "TRIM for SSDs and defragmentation for hard drives, with Windows' own schedule.", "dfrgui.exe", "performance/storage/drives", ["SSD", "HDD"]),
        Settings("disks-volumes", "Disks and volumes", "Drive health, partitions and file systems.", "ms-settings:disksandvolumes", "performance/storage/diagnostics", ["SSD", "HDD", "Diagnostics"]),
        WinTool("resource-monitor", "Resource Monitor", "Disk, network, memory and processor activity per process.", "resmon.exe", "performance/storage/diagnostics", ["SSD", "HDD", "RAM", "CPU", "Diagnostics"], also: ["repair/diagnostics"]),
        WinTool("task-manager", "Task Manager", "Processes, performance and startup apps, and the place to end a program.", "taskmgr.exe", "performance/cpu/diagnostics", ["CPU", "RAM"]),

        // ---- Gaming
        Settings("game-mode", "Game Mode", "Windows' own switch. It is on by default and best left on.", "ms-settings:gaming-gamemode", "gaming/windows", ["Gaming"]),
        Settings("game-bar", "Game Bar", "Whether the controller's Xbox button opens Game Bar.", "ms-settings:gaming-gamebar", "gaming/windows", ["Gaming", "Controller"]),
        Settings("captures", "Captures (Game DVR)", "Background recording, clip length and quality. Recording in the background is off by default.", "ms-settings:gaming-gamedvr", "gaming/capture", ["Gaming", "Background"]),
        Settings("mouse", "Mouse settings", "Pointer speed, primary button and scrolling.", "ms-settings:mousetouchpad", "devices/hid", ["Mouse"], also: ["gaming/input"]),
        Page("tweak-profiles", "Amethyst profiles", "Reviewed sets of tweaks, including one for fewer interruptions in games.", "profiles", "gaming/profiles", ["Gaming"]),

        // ---- Network
        Page("net-profiles", "Network Profiles", "Driver defaults, Maximum Stability or your own saved settings, previewed against this PC.", "netprofiles", "network/profiles", ["Ethernet", "Wi-Fi"]),
        Page("net-adapter", "Network Adapter", "RSS, RSC, interrupt moderation, offloads, buffers and power management.", "netadapter", "network/adapter", ["Ethernet", "Wi-Fi", "Power saving"], also: ["devices/network"]),
        Page("net-advanced", "Advanced adapter properties", "Every advanced property your network drivers expose.", "netadvanced", "network/adapter", ["Ethernet", "Wi-Fi", "Advanced"]),
        Page("net-tcp", "TCP/IP", "See TCP settings and put back Windows' defaults, check the MTU, and IPv4 and IPv6.", "nettcp", "network/tcpip", ["Ethernet", "Wi-Fi"]),
        Page("net-dns", "DNS", "DNS servers per adapter, presets, the DNS cache and resolver comparison.", "netdns", "network/dns", ["Ethernet", "Wi-Fi", "Privacy"]),
        Page("net-ethernet", "Ethernet", "Speed and duplex, flow control, jumbo frames and Energy-Efficient Ethernet.", "netethernet", "network/ethernet", ["Ethernet"]),
        Page("net-wifi", "Wi-Fi", "Signal, channel, band and wireless adapter settings.", "netwifi", "network/wifi", ["Wi-Fi"]),
        Page("net-latency", "Latency and Responsiveness", "Measure ping, jitter, packet loss and latency under load.", "netlatency", "network/latency", ["Latency", "Diagnostics", "Gaming"], also: ["network/diagnostics"]),
        Page("net-diagnostics", "Network Diagnostics", "Tests that find whether a problem is the adapter, router, DNS or ISP.", "netdiag", "network/diagnostics", ["Ethernet", "Wi-Fi", "Diagnostics"], also: ["repair/network"]),
        Page("net-stability", "Network Stability", "Link negotiation, errors, DHCP, DNS reliability and Wi-Fi disconnects.", "netstability", "network/diagnostics", ["Ethernet", "Wi-Fi", "Diagnostics"]),
        Page("net-recovery", "Network reset and recovery", "Undo network changes, renew DHCP, restart an adapter, or reset Winsock and TCP/IP.", "netrecovery", "network/repair", ["Ethernet", "Wi-Fi", "Repair"], also: ["repair/network"]),

        // ---- Services
        Page("services-windows", "Windows services", "Search every service, see what depends on it, and change how it starts. Security services are locked.", "services", "services/windows", ["Service", "Background"]),
        Page("services-application", "Application services", "Services that programs other than Windows installed: updaters, launchers and helpers.", "services", "services/application", ["Service", "Background"], args: "thirdParty"),
        Page("services-hardware", "Hardware-related services", "Services for Bluetooth, audio, printing, Wi-Fi and hardware makers' software.", "services", "services/hardware", ["Service", "Bluetooth", "Audio", "GPU"], args: "hardware"),
        WinTool("services-console", "Services console", "Windows' own services window, for stopping, starting and recovery options.", "services.msc", "services/windows", ["Service", "Advanced"]),

        // ---- Cleanup
        Settings("storage-settings", "Storage", "What is using space, by category, and cleanup recommendations.", "ms-settings:storagesense", "cleanup/storage", ["Disk space", "SSD", "HDD"]),
        WinTool("disk-cleanup", "Disk Cleanup", "The classic cleanup tool, including old Windows installations.", "cleanmgr.exe", "cleanup/storage", ["Disk space"]),
        Settings("installed-apps", "Installed apps", "Uninstall programs and Store apps (AppX), or repair and reset them.", "ms-settings:appsfeatures", "cleanup/apps", ["Disk space", "Background"]),
        WinTool("task-scheduler", "Task Scheduler", "Everything Windows and other programs run on a schedule. Disable a task rather than deleting it.", "taskschd.msc", "cleanup/tasks", ["Startup", "Background", "Advanced"], also: ["system/startup", "system/background"]),

        Page("storage-use", "Storage Use", "Free space, and what temporary files and caches take up.", "storage", "cleanup/storage", ["Disk space", "SSD", "HDD"]),
        Page("disk-health", "Storage Health", "What each disk reports about its health, wear and temperature.", "diskhealth", "performance/storage/diagnostics", ["SSD", "HDD", "Diagnostics"]),
        Page("installed-programs", "Installed programs by size", "Every desktop program with its size, version, publisher and install date.", "installed", "cleanup/apps", ["Disk space"]),
        Page("task-list", "Scheduled tasks", "What Windows and other programs run on a schedule, and what each task starts.", "tasks", "cleanup/tasks", ["Startup", "Background"]),
        WinTool("disk-management", "Disk Management", "Partitions and drive letters. Deleting or formatting a volume erases it.", "diskmgmt.msc", "cleanup/storage", ["SSD", "HDD", "Advanced"]),

        // ---- Privacy
        Settings("privacy-general", "Recommendations and offers", "Advertising ID, language list access and suggested content, in Windows Settings.", "ms-settings:privacy", "privacy/advertising", ["Privacy"]),
        Settings("privacy-diagnostics", "Diagnostics and feedback", "Diagnostic data level, viewing and deleting it.", "ms-settings:privacy-feedback", "privacy/diagnostic-data", ["Privacy"]),
        Settings("privacy-activity", "Activity history", "Clear what Windows has stored.", "ms-settings:privacy-activityhistory", "privacy/activity", ["Privacy"]),
        Settings("privacy-location", "Location access", "Which apps may use your location.", "ms-settings:privacy-location", "privacy/permissions", ["Privacy"]),
        Settings("privacy-camera", "Camera access", "Which apps may use the camera.", "ms-settings:privacy-webcam", "privacy/permissions", ["Privacy"]),
        Settings("privacy-microphone", "Microphone access", "Which apps may use the microphone.", "ms-settings:privacy-microphone", "privacy/permissions", ["Privacy", "Audio"]),

        // ---- Power
        Page("power-plans", "Power Plans", "Switch or delete plans and set processor limits.", "power", "power/plans", ["CPU", "Power saving"]),
        Settings("sleep", "Screen and sleep", "When the screen turns off and the PC sleeps.", "ms-settings:powersleep", "power/sleep", ["Power saving", "Laptop"]),
        WinTool("usb-power", "USB selective suspend", "Lets Windows power down idle USB devices. In the window that opens: USB settings.", "control.exe", "power/usb", ["USB", "Power saving"], "powercfg.cpl,,3", also: ["devices/usb"]),
        WinTool("pcie-power", "PCIe link state power management", "Power saving for PCI Express devices. In the window that opens: PCI Express.", "control.exe", "power/pcie", ["GPU", "SSD", "Power saving"], "powercfg.cpl,,3"),

        // ---- Devices
        Page("device-list", "Devices and Drivers", "Every connected device with its driver version, date and maker, and any problem Windows reports.", "devices", "devices/inspection", ["Diagnostics", "USB", "GPU", "Audio"]),
        WinTool("device-manager", "Device Manager", "Update, disable or roll back drivers.", "devmgmt.msc", "devices/inspection", ["Advanced", "USB"]),
        Settings("usb-settings", "USB settings", "Connection notifications and battery saver for USB devices.", "ms-settings:usb", "devices/usb", ["USB"]),
        Settings("bluetooth", "Bluetooth and devices", "Pair, remove and configure Bluetooth devices.", "ms-settings:bluetooth", "devices/bluetooth", ["Bluetooth"]),
        Settings("sound", "Sound", "Output, input, formats and audio enhancements.", "ms-settings:sound", "devices/audio", ["Audio"]),
        Settings("printers", "Printers and scanners", "Add, remove and set up printers.", "ms-settings:printers", "devices/printers", ["Printer"]),
        WinTool("game-controllers", "Game controllers", "Test buttons and axes, and calibrate.", "joy.cpl", "devices/hid", ["Controller", "Gaming"], also: ["gaming/input"]),
        Settings("typing", "Typing", "Autocorrect, suggestions and keyboard behaviour.", "ms-settings:typing", "devices/hid", ["Keyboard"]),

        WinTool("msinfo", "System Information (Windows)", "Windows' own full hardware and driver report.", "msinfo32.exe", "devices/inspection", ["Diagnostics", "Advanced"]),

        // ---- Windows features
        Page("feature-state", "Virtualization and Windows features", "Whether virtualization (VBS, Hyper-V, WSL, Sandbox) and optional components are on. Read-only.", "features", "features/virtualization", ["Virtualization", "Diagnostics"]),
        WinTool("optional-features", "Turn Windows features on or off", "Hyper-V, Windows Sandbox, WSL, .NET Framework 3.5 and more.", "optionalfeatures.exe", "features/components", ["Virtualization"], also: ["features/virtualization"]),
        Settings("optional-components", "Optional features", "Downloadable components such as OpenSSH, fonts and legacy tools.", "ms-settings:optionalfeatures", "features/components", ["Disk space"]),

        // ---- Repair
        Settings("troubleshooters", "Troubleshooters", "Windows' own fixes for audio, network, printers, Bluetooth and more.", "ms-settings:troubleshoot", "repair/diagnostics", ["Repair", "Audio", "Printer", "Bluetooth"]),
        WinTool("reliability", "Reliability history", "A timeline of crashes, failed updates and driver installs.", "perfmon.exe", "repair/diagnostics", ["Repair", "Diagnostics"], "/rel"),
        WinTool("event-viewer", "Event Viewer", "Windows' error and warning logs.", "eventvwr.msc", "repair/diagnostics", ["Diagnostics", "Advanced"]),
        Page("restore-backups", "Amethyst backups", "Roll back one change or many from the original values Amethyst saved.", "backups", "repair/restore", ["Repair"]),
        WinTool("system-restore", "System Restore", "Return Windows to a restore point.", "rstrui.exe", "repair/restore", ["Repair"]),
        Settings("recovery", "Recovery options", "Reset this PC, reinstall Windows with Windows Update, or start in recovery.", "ms-settings:recovery", "repair/restore", ["Repair"]),
    ];

    private static readonly Dictionary<string, Tool> ById = All.ToDictionary(t => t.Id);
    public static Tool? Find(string id) => ById.GetValueOrDefault(id);

    private static Tool Page(string id, string name, string description, string page, string place, string[] tags, string[]? also = null, string? requires = null, string? args = null) =>
        new("tool:" + id, name, description, ToolKind.Page, page, place, tags, args, also, requires);
    private static Tool Settings(string id, string name, string description, string uri, string place, string[] tags, string? args = null, string[]? also = null) =>
        new("tool:" + id, name, description, uri.StartsWith("ms-settings:", StringComparison.Ordinal) ? ToolKind.WindowsSettings : ToolKind.WindowsTool, uri, place, tags, args, also);
    private static Tool WinTool(string id, string name, string description, string exe, string place, string[] tags, string? args = null, string[]? also = null) =>
        new("tool:" + id, name, description, ToolKind.WindowsTool, exe, place, tags, args, also);
}

/// <summary>What this PC has, for "works on this PC". Read once.</summary>
public static class HardwareFacts
{
    private static readonly Lazy<HashSet<string>> Present = new(() =>
    {
        var set = new HashSet<string>();
        foreach (var g in SystemInfo.SystemInfoService.Collect().Gpus)
        {
            if (g.NvidiaVersion != null) set.Add("nvidia");
            else if (g.Name.Contains("AMD", StringComparison.OrdinalIgnoreCase) || g.Name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)) set.Add("amd");
        }
        if (PowerService.HasBattery) set.Add("battery");
        return set;
    });

    public static IReadOnlyList<string> Known { get; } = ["nvidia", "amd", "battery"];
    public static bool Has(string? requirement) => requirement == null || Present.Value.Contains(requirement);
    public static string Describe(string requirement) => requirement switch { "nvidia" => "an NVIDIA graphics card", "amd" => "an AMD graphics card", "battery" => "a battery", _ => requirement };
}
