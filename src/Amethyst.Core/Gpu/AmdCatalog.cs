using static Amethyst.Core.Gpu.ComponentRule;

namespace Amethyst.Core.Gpu;

/// <summary>
/// AMD Radeon software Amethyst recognises. The names, services and tasks follow what AMD's Adrenalin
/// installer registers; Radeon Software Slimmer (GPL-3.0, github.com/GSDragoon/RadeonSoftwareSlimmer) was used
/// as a reference for which ones exist, and no code was taken from it. Chipset, Ryzen and audio drivers that AMD
/// also publishes are never listed.
/// </summary>
public static class AmdCatalog
{
    private const GpuVendor V = GpuVendor.Amd;

    /// <summary>AMD programs that aren't graphics software: never shown.</summary>
    public static readonly string[] NotGraphics =
    [
        "Chipset", "GPIO", "PCI", "PSP", "Ryzen", "SMBus", "3D V-Cache", "Application Compatibility Database",
        "PPM Provisioning", "AMD Interface", "I2C", "SFH", "UART", "USB", "SATA", "RAID", "Wireless", "Bluetooth", "Audio CoProcessor",
    ];

    public static readonly IReadOnlyList<ComponentRule> Rules =
    [
        // ---------- Essential ----------
        new()
        {
            Id = "amd.software", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "AMD Software: Adrenalin Edition",
            Description = "Radeon Software, the control panel for graphics settings, FreeSync, Radeon Super Resolution and per-game profiles.",
            KeptReason = "Uninstalling it removes the display driver too. To install a driver without it, use Fresh driver installation with \"Driver only\".",
            DisplayName = R(@"^AMD Software"),
            ManifestPackage = R(@"^AMD Software|Radeon Software|Radeon Settings"),
            Processes = ["RadeonSoftware", "AMDRSServ"],
        },
        new()
        {
            Id = "amd.driver", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "AMD display driver",
            Description = "The graphics driver with Vulkan, OpenGL and OpenCL support.",
            KeptReason = "Required for the GPU to work.",
            ManifestPackage = R(@"Display Driver|Graphics Driver|^AMD Display|^Display$"),
        },

        // ---------- Optional software ----------
        new()
        {
            Id = "amd.bugreport", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "AMD Bug Report Tool",
            Description = "Collects system information to send bug reports to AMD.",
            Consequence = "You can't send bug reports to AMD from the tool.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Recommended,
            DisplayName = R(@"^AMD Bug Report"), ManifestPackage = R(@"Bug Report"),
        },
        new()
        {
            Id = "amd.installmanager", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "AMD Install Manager",
            Description = "Installs and updates AMD software packages. AMD's driver installer brings it back when needed.",
            Consequence = "Radeon Software can't download and install updates by itself; install new drivers manually or with Fresh driver installation.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal,
            DisplayName = R(@"^AMD Install Manager"), ManifestPackage = R(@"Install Manager"),
        },
        new()
        {
            Id = "amd.link", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "AMD Link",
            Description = "Game and media streaming to phones, tablets and TVs.",
            Consequence = "AMD Link streaming stops working.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal,
            DisplayName = R(@"^AMD Link"), ManifestPackage = R(@"AMD Link"),
        },
        new()
        {
            Id = "amd.privacyview", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "AMD Privacy View",
            Description = "Eye-tracking screen blur for supported laptops.",
            Consequence = "Privacy View stops working.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal,
            DisplayName = R(@"^AMD Privacy View"), ManifestPackage = R(@"Privacy View"),
        },
        new()
        {
            Id = "amd.noisesuppression", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "AMD Noise Suppression",
            Description = "AI noise removal for microphones and speakers.",
            Consequence = "AMD's noise removal stops working in every app that uses it.",
            Method = RemovalMethod.Uninstall,
            DisplayName = R(@"^AMD Noise Suppression"), ManifestPackage = R(@"Noise Suppression"),
        },

        // ---------- Background ----------
        new()
        {
            Id = "amd.svc.crashdefender", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "AMD Crash Defender",
            Description = "Watches for driver crashes and collects data for AMD's bug reports.",
            Consequence = "After a driver timeout, AMD won't collect a crash report. Windows still recovers the driver.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Recommended,
            Services = ["AMD Crash Defender Service"],
        },
        new()
        {
            Id = "amd.svc.crashdefender.driver", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "AMD Crash Defender drivers",
            Description = "Kernel drivers (amdfendr, amdfendrmgr) the Crash Defender service uses.",
            Consequence = "Same as Crash Defender. Kernel drivers change at the next restart.",
            Method = RemovalMethod.DisableService, Restart = RestartNeed.Restart,
            Services = ["amdfendr", "amdfendrmgr"],
        },
        new()
        {
            Id = "amd.svc.log", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "AMD Log Utility",
            Description = "Writes driver diagnostic logs.",
            Consequence = "Fewer logs for AMD support.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Recommended, Restart = RestartNeed.MayNeedRestart,
            Services = ["amdlog", "AMD Log Utility"],
        },
        new()
        {
            Id = "amd.svc.uep", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "AMD User Experience Program",
            Description = "Starts AMD's usage data collection (AUEP).",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Recommended,
            Services = ["AUEPLauncher"], Processes = ["AUEPMaster", "AUEPDU"],
        },
        new()
        {
            Id = "amd.svc.events", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "AMD External Events Utility",
            Description = "Handles display events: hotkeys, display switching and, on some systems, FreeSync and Vari-Bright.",
            Consequence = "FreeSync, display hotkeys or brightness features can stop working on some systems. Keep it unless you know you don't need it.",
            Method = RemovalMethod.DisableService, Restart = RestartNeed.MayNeedRestart,
            Services = ["AMD External Events Utility"], Processes = ["atieclxx", "atiesrxx"],
        },
        new()
        {
            Id = "amd.task.relive", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "Radeon ReLive at sign-in",
            Description = "Starts ReLive recording and streaming in the background at sign-in (StartDVR).",
            Consequence = "Instant Replay and recording start only when you open Radeon Software.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Minimal,
            TaskName = R(@"^StartDVR$"), Processes = ["amddvr", "AMDRSSrcExt"],
        },
        new()
        {
            Id = "amd.task.dvranalytics", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "ReLive analytics",
            Description = "Sends ReLive usage data to AMD (DVRAnalytics).",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^DVRAnalytics$"),
        },
        new()
        {
            Id = "amd.task.uep", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "AMD User Experience Program task",
            Description = "Starts AMD's usage data collection at sign-in (StartAUEP).",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^StartAUEP$"),
        },
        new()
        {
            Id = "amd.task.radeonsoftware", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "Radeon Software at sign-in",
            Description = "Starts Radeon Software in the tray at sign-in (StartCN, StartCNBM).",
            Consequence = "The tray icon, in-game overlay hotkey and performance metrics overlay aren't available until you open Radeon Software. Driver settings still apply.",
            Method = RemovalMethod.DisableTask,
            TaskName = R(@"^StartCN(BM)?$"),
        },
        new()
        {
            Id = "amd.task.updates", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "AMD update checks",
            Description = "Scheduled checks for AMD software and AMD Link updates.",
            Consequence = "No update notices from AMD.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^(AMDInstallLauncher|AMDLinkUpdate|ModifyLinkUpdate|AMD.*Update)"),
        },
        new()
        {
            Id = "amd.startup.rsx", Vendor = V, Kind = ComponentKind.Startup, Category = ComponentCategory.Background,
            Name = "Radeon Software launcher at sign-in",
            Description = "The Radeon Software launcher's own startup entry (an app startup task Windows lists in Task Manager).",
            Consequence = "Radeon Software doesn't start in the tray at sign-in; open it from the Start menu when you need it.",
            Method = RemovalMethod.DisableStartup,
        },
        new()
        {
            Id = "amd.files.installer", Vendor = V, Kind = ComponentKind.Files, Category = ComponentCategory.Background,
            Name = "AMD installer files",
            Description = "AMD's installer unpacks every driver it installs into C:\\AMD and leaves it there, often several GB.",
            Consequence = "Nothing; the files are copies of installers.",
            Method = RemovalMethod.DeleteFiles, Preset = PresetLevel.Recommended,
            Folders = [@"%SystemDrive%\AMD"],
        },
    ];

    /// <summary>The Radeon Software launcher's startup task (Windows app startup task state: 2 enabled, 1 disabled).</summary>
    public const string RsxStartupKey = @"HKCU\Software\Classes\Local Settings\Software\Microsoft\Windows\CurrentVersion\AppModel\SystemAppData\AdvancedMicroDevicesInc-RSXCM_fhmx3h6dzfmvj\launcherrsxruntimeTask";
}
