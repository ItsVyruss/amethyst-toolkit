using static Amethyst.Core.Gpu.ComponentRule;

namespace Amethyst.Core.Gpu;

/// <summary>
/// NVIDIA software Amethyst recognises. Installed packages are identified by NVIDIA's installer package ids
/// (the uninstall key names end in "_Display.Driver", "_FrameViewSdk"…), which are stable across driver
/// versions, rather than by display names. The display driver, PhysX, the installer core and the Control
/// Panel's service are protected.
/// </summary>
public static class NvidiaCatalog
{
    private const GpuVendor V = GpuVendor.Nvidia;

    public static readonly IReadOnlyList<ComponentRule> Rules =
    [
        // ---------- Essential ----------
        new()
        {
            Id = "nv.driver", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA graphics driver",
            Description = "The display driver itself, with the NVIDIA Control Panel, CUDA, OpenCL, Vulkan and NVENC/NVDEC that ship inside it.",
            KeptReason = "Required for the GPU to work. Removing it is a driver uninstall, which this tool doesn't do.",
            PackageIds = ["Display.Driver"], PackageFolders = ["Display.Driver"],
        },
        new()
        {
            Id = "nv.optimus", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA Optimus",
            Description = "Switches laptops between the integrated and the NVIDIA GPU.",
            KeptReason = "Laptops need it to use the NVIDIA GPU at all.",
            PackageIds = ["Display.Optimus"], PackageFolders = ["Display.Optimus"],
        },
        new()
        {
            Id = "nv.installer", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA Install Application",
            Description = "NVIDIA's installer core. Windows uses it to update, repair or uninstall the driver.",
            KeptReason = "Without it the driver can't be updated or uninstalled cleanly.",
            PackageIds = ["NVI2"], PackageFolders = ["NVI2"],
        },
        new()
        {
            Id = "nv.controlpanel", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA Control Panel",
            Description = "Driver settings: 3D settings, resolution, colour, G-SYNC. With current drivers it's installed alongside the driver.",
            KeptReason = "Always kept, so you can still change driver settings.",
            PackageIds = ["Display.ControlPanel", "NvCpl"], PackageFolders = ["Display.ControlPanel", "NvCpl"],
        },
        new()
        {
            Id = "nv.physx", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA PhysX System Software",
            Description = "GPU physics used by some games.",
            KeptReason = "Games that use PhysX fail to start or fall back to slow CPU physics without it.",
            PackageIds = ["PhysX"], DisplayName = R(@"^NVIDIA PhysX"), PackageFolders = ["PhysX"],
        },
        new()
        {
            Id = "nv.cuda", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "NVIDIA CUDA software",
            Description = "CUDA toolkit or runtime installed separately from the driver.",
            KeptReason = "Apps you installed it for need it. Uninstall it from Windows Settings if you don't use them.",
            DisplayName = R(@"^NVIDIA (CUDA|Nsight)"),
        },
        new()
        {
            Id = "nv.svc.display", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Essential,
            Name = "NVIDIA Display Container LS",
            Description = "Runs the NVIDIA Control Panel's background part and display settings such as colour and scaling.",
            KeptReason = "The NVIDIA Control Panel doesn't open without it, and some display settings stop applying.",
            Services = ["NVDisplay.ContainerLocalSystem"],
        },

        new()
        {
            Id = "nv.msvc", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Essential,
            Name = "Microsoft Visual C++ runtime",
            Description = "Microsoft's runtime libraries, installed if the PC doesn't have them.",
            KeptReason = "NVIDIA's own tools are built with it and don't start without it.",
            PackageFolders = ["MSVCRT", "MSVCRuntime"],
        },

        // ---------- Optional software ----------
        new()
        {
            Id = "nv.app", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA App",
            Description = "NVIDIA's companion app: driver update notifications, in-game overlay, recording, game settings optimisation and G-Assist.",
            Consequence = "No overlay, Instant Replay, game optimisation or driver update notices. The NVIDIA Control Panel keeps working; you download drivers yourself (or with Fresh driver installation here).",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["Display.NvApp", "NvApp"], DisplayName = R(@"^NVIDIA App$"),
            PackageFolders = ["NvApp", "NvApp.MessageBus", "NvBackend", "NvContainer", "NvModuleTracker", "Display.Update", "Update.Core", "NvPlugin"],
            Processes = ["NVIDIA App", "NVIDIA Overlay", "NVIDIA Share", "nvcontainer"],
        },
        new()
        {
            Id = "nv.gfe", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "GeForce Experience",
            Description = "The older companion app, replaced by the NVIDIA App: overlay, ShadowPlay recording, game optimisation and driver downloads.",
            Consequence = "No ShadowPlay, overlay or game optimisation, and no driver download notices.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["Display.GFExperience", "GFExperience"], DisplayName = R(@"^NVIDIA GeForce Experience"),
            PackageFolders = ["GFExperience", "GFExperience.NvStreamSrv", "NvTelemetry"],
            Processes = ["NVIDIA GeForce Experience", "NVIDIA Share"],
        },
        new()
        {
            Id = "nv.shadowplay", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA ShadowPlay",
            Description = "Recording, Instant Replay and broadcasting for the NVIDIA App or GeForce Experience overlay.",
            Consequence = "Recording and Instant Replay from the NVIDIA overlay stop working. Game Bar and other recorders are unaffected.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["ShadowPlay"], PackageFolders = ["ShadowPlay"],
        },
        new()
        {
            Id = "nv.frameview", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA FrameView SDK",
            Description = "Frame-time and power measurement used by the NVIDIA App's performance overlay and some benchmarking tools.",
            Consequence = "The NVIDIA App's performance overlay can't show frame times or power. Games don't use it.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Recommended, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["FrameViewSdk", "FrameViewSDK"], DisplayName = R(@"^NVIDIA FrameView SDK"), PackageFolders = ["FrameViewSdk", "FrameViewSDK"],
        },
        new()
        {
            Id = "nv.telemetry.client", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA Telemetry Client",
            Description = "Sends usage and crash data to NVIDIA. Shipped with older drivers.",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Recommended, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["NvTelemetry"], DisplayName = R(@"^NVIDIA Telemetry"),
        },
        new()
        {
            Id = "nv.vad", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA Virtual Audio Device",
            Description = "A virtual sound device the overlay and NVIDIA Broadcast use to capture audio.",
            Consequence = "Recordings from the NVIDIA overlay have no sound, and NVIDIA Broadcast's audio effects stop working.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.Restart,
            PackageIds = ["NvVAD"], DisplayName = R(@"^NVIDIA Virtual Audio Device"), PackageFolders = ["NvVAD"],
        },
        new()
        {
            Id = "nv.3dvision", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA 3D Vision",
            Description = "Stereoscopic 3D support for discontinued 3D Vision glasses.",
            Consequence = "3D Vision glasses stop working.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["Display.3DVision", "3DVision"], DisplayName = R(@"^NVIDIA 3D Vision"), PackageFolders = ["Display.3DVision", "3DVision"],
        },
        new()
        {
            Id = "nv.ansel", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA Ansel",
            Description = "In-game photo mode and filters for the games that support it.",
            Consequence = "Ansel photo mode and filters stop working. Other screenshots are unaffected.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["Ansel"], DisplayName = R(@"^NVIDIA Ansel"), PackageFolders = ["NvCamera", "Ansel"],
        },
        new()
        {
            Id = "nv.shield", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA SHIELD controller driver",
            Description = "Driver for NVIDIA's discontinued SHIELD wireless controller.",
            Consequence = "A SHIELD controller stops working with this PC.",
            Method = RemovalMethod.Uninstall, Preset = PresetLevel.Minimal, Restart = RestartNeed.MayNeedRestart,
            PackageIds = ["ShieldWirelessController"], DisplayName = R(@"^NVIDIA SHIELD Wireless Controller"), PackageFolders = ["ShieldWirelessController"],
        },
        new()
        {
            Id = "nv.hdaudio", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA HD Audio Driver",
            Description = "Sends sound over HDMI and DisplayPort to monitors and TVs with speakers.",
            Consequence = "No sound through your monitor's or TV's speakers over HDMI or DisplayPort. Keep it if you use them.",
            Method = RemovalMethod.Uninstall, Restart = RestartNeed.Restart,
            PackageIds = ["HDAudio.Driver", "HDAudio"], DisplayName = R(@"^NVIDIA HD Audio"), PackageFolders = ["HDAudio"],
        },
        new()
        {
            Id = "nv.usbc", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA USB-C driver",
            Description = "Driver for the VirtualLink USB-C port on some RTX 20-series cards.",
            Consequence = "Devices plugged into the graphics card's USB-C port stop working.",
            Method = RemovalMethod.Uninstall, Restart = RestartNeed.Restart,
            PackageIds = ["USBC"], DisplayName = R(@"^NVIDIA USBC"), PackageFolders = ["USBC", "PPC"],
        },
        new()
        {
            Id = "nv.broadcast", Vendor = V, Kind = ComponentKind.Software, Category = ComponentCategory.Optional,
            Name = "NVIDIA Broadcast",
            Description = "AI noise removal, virtual background and camera effects for streaming and calls.",
            Consequence = "Noise removal and camera effects stop working in every app that uses them.",
            Method = RemovalMethod.Uninstall, Restart = RestartNeed.MayNeedRestart,
            DisplayName = R(@"^NVIDIA Broadcast"), Processes = ["NVIDIA Broadcast"],
        },

        // ---------- Background ----------
        new()
        {
            Id = "nv.svc.container", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "NVIDIA LocalSystem Container",
            Description = "Background service for the NVIDIA App and GeForce Experience: overlay, recording, game optimisation and driver downloads.",
            Consequence = "The NVIDIA App's overlay, recording and driver downloads stop working until it's enabled again. The Control Panel is unaffected.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Minimal,
            Services = ["NvContainerLocalSystem"], Processes = ["nvcontainer"],
        },
        new()
        {
            Id = "nv.svc.frameview", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "NVIDIA FrameView SDK service",
            Description = "Runs the FrameView SDK's measurements in the background.",
            Consequence = "The NVIDIA App's performance overlay can't show frame times or power.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Recommended,
            Services = ["FvSvc"],
        },
        new()
        {
            Id = "nv.svc.telemetry", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "NVIDIA Telemetry Container",
            Description = "Collects and sends usage data to NVIDIA (older drivers).",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.DisableService, Preset = PresetLevel.Recommended,
            Services = ["NvTelemetryContainer"],
        },
        new()
        {
            Id = "nv.svc.broadcast", Vendor = V, Kind = ComponentKind.Service, Category = ComponentCategory.Background,
            Name = "NVIDIA Broadcast service",
            Description = "Runs NVIDIA Broadcast's effects in the background.",
            Consequence = "NVIDIA Broadcast's effects stop working until it's enabled again.",
            Method = RemovalMethod.DisableService,
            Services = ["NvBroadcast.ContainerLocalSystem"],
        },
        new()
        {
            Id = "nv.task.telemetry", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "NVIDIA telemetry reports",
            Description = "Scheduled tasks that collect and send NVIDIA telemetry (NvTmRep, NvTmMon).",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^NvTm(Rep|Mon)"),
        },
        new()
        {
            Id = "nv.task.updatecheck", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "NVIDIA driver update check",
            Description = "Checks daily for new drivers.",
            Consequence = "No driver update notices from NVIDIA.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^NvDriverUpdateCheckDaily"),
        },
        new()
        {
            Id = "nv.task.selfupdate", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "GeForce Experience self-update",
            Description = "Keeps GeForce Experience up to date.",
            Consequence = "GeForce Experience stops updating itself.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Recommended,
            TaskName = R(@"^NVIDIA GeForce Experience SelfUpdate"),
        },
        new()
        {
            Id = "nv.task.node", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "NVIDIA node launcher",
            Description = "Starts a background part of GeForce Experience and the NVIDIA App at sign-in.",
            Consequence = "Some NVIDIA App or GeForce Experience features start only when you open the app.",
            Method = RemovalMethod.DisableTask, Preset = PresetLevel.Minimal,
            TaskName = R(@"^NvNodeLauncher"),
        },
        new()
        {
            Id = "nv.task.profiles", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "NVIDIA game profile updates",
            Description = "Downloads updated per-game driver profiles between driver releases.",
            Consequence = "New games get their optimised driver profile only with the next driver.",
            Method = RemovalMethod.DisableTask,
            TaskName = R(@"^NvProfileUpdater"),
        },
        new()
        {
            Id = "nv.task.batteryboost", Vendor = V, Kind = ComponentKind.Task, Category = ComponentCategory.Background,
            Name = "NVIDIA Battery Boost check",
            Description = "Checks Battery Boost settings at sign-in on laptops.",
            Consequence = "Battery Boost may not apply its settings at sign-in.",
            Method = RemovalMethod.DisableTask,
            TaskName = R(@"^NvBatteryBoostCheck"),
        },
        new()
        {
            Id = "nv.startup.backend", Vendor = V, Kind = ComponentKind.Startup, Category = ComponentCategory.Background,
            Name = "NVIDIA background helpers at sign-in",
            Description = "Startup entries for NVIDIA Backend and ShadowPlay.",
            Consequence = "The overlay and recording start only when you open the NVIDIA App.",
            Method = RemovalMethod.DisableStartup, Preset = PresetLevel.Minimal,
            Startup = R(@"^(NvBackend|ShadowPlay)$"),
        },
        new()
        {
            Id = "nv.setting.telemetry", Vendor = V, Kind = ComponentKind.Setting, Category = ComponentCategory.Background,
            Name = "NVIDIA telemetry opt-out",
            Description = "The telemetry choice stored by NVIDIA Control Panel, set to opt out.",
            Consequence = "Nothing you'd notice.",
            Method = RemovalMethod.RegistrySetting, Preset = PresetLevel.Recommended,
            Settings =
            [
                (@"HKLM\SOFTWARE\NVIDIA Corporation\NvControlPanel2\Client", "OptInOrOutPreference", 0),
            ],
        },
        new()
        {
            Id = "nv.files.downloads", Vendor = V, Kind = ComponentKind.Files, Category = ComponentCategory.Background,
            Name = "NVIDIA driver download cache",
            Description = "Drivers the NVIDIA App or GeForce Experience downloaded, kept after installing.",
            Consequence = "Nothing; the files are copies of installers. A pending update would download again.",
            Method = RemovalMethod.DeleteFiles, Preset = PresetLevel.Recommended,
            Folders = [@"%ProgramData%\NVIDIA Corporation\Downloader"],
        },
        new()
        {
            Id = "nv.files.extracted", Vendor = V, Kind = ComponentKind.Files, Category = ComponentCategory.Background,
            Name = "Old NVIDIA installer files",
            Description = "Folders older NVIDIA installers unpacked themselves into and left behind.",
            Consequence = "Nothing; they are copies of installers.",
            Method = RemovalMethod.DeleteFiles, Preset = PresetLevel.Recommended,
            Folders = [@"%SystemDrive%\NVIDIA"],
        },
    ];

    /// <summary>NVIDIA package folders the canonical "driver only" install keeps (with HDAudio and PhysX when wanted).</summary>
    public static readonly string[] EssentialFolders = ["Display.Driver", "Display.Optimus", "Display.ControlPanel", "NvCpl", "NVI2", "PhysX"];
}
