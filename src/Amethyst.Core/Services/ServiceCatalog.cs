namespace Amethyst.Core.Services;

public enum ServiceSafety
{
    /// <summary>Amethyst never changes it.</summary>
    Locked,
    /// <summary>A known Windows component some people don't use.</summary>
    Optional,
    /// <summary>Installed by another program: changing it can break that program.</summary>
    ThirdParty,
}

/// <param name="Reason">Why it is locked, or what stops working without it.</param>
public sealed record ServiceAdvice(ServiceSafety Safety, string Reason);

/// <summary>
/// Which services may be changed. The rule is an allow list: a Windows service can be changed only if it is listed
/// here with what depends on it. Everything else that is part of Windows stays locked, because "not known to be
/// needed" isn't evidence that it is safe to turn off.
/// </summary>
public static class ServiceCatalog
{
    internal static readonly ServiceAdvice ProtectedProcess = new(ServiceSafety.Locked, "Windows runs it as a protected process, as it does for security software.");

    /// <summary>Known optional Windows services and what you lose without them.</summary>
    public static readonly IReadOnlyDictionary<string, string> Optional = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["DiagTrack"] = "Sends diagnostic data to Microsoft. Some support tools and Insider features need it.",
        ["dmwappushservice"] = "Routes device management messages. Work and school PCs may need it.",
        ["Fax"] = "Sends and receives faxes.",
        ["lfsvc"] = "Location. Weather, maps, Find my device and automatic time zone stop working.",
        ["MapsBroker"] = "Downloaded maps for the retired Maps app.",
        ["PhoneSvc"] = "Calls on devices with a phone modem, and some Phone Link features.",
        ["PrintNotify"] = "Printer dialogs and notifications for some printers.",
        ["RemoteRegistry"] = "Lets other computers edit this PC's registry. Rarely needed at home.",
        ["RetailDemo"] = "Shop display mode. Does nothing on a normal PC.",
        ["SCardSvr"] = "Smart cards, including some work sign-in cards.",
        ["ScDeviceEnum"] = "Smart card readers.",
        ["SCPolicySvc"] = "Locks the PC when a smart card is removed.",
        ["SEMgrSvc"] = "Payments and contactless (NFC).",
        ["SensorService"] = "Screen rotation and automatic brightness on laptops and tablets.",
        ["SensorDataService"] = "Sensor readings on laptops and tablets.",
        ["SensrSvc"] = "Automatic screen brightness on laptops and tablets.",
        ["SharedAccess"] = "Mobile hotspot and Internet Connection Sharing. Some virtual machines and Windows Sandbox use it.",
        ["Spooler"] = "Printing, including \"Print to PDF\".",
        ["SysMain"] = "Preloads apps you use often. Turning it off usually makes apps open slower, not faster.",
        ["TrkWks"] = "Keeps shortcuts working when files move between drives.",
        ["WalletService"] = "Stored cards and passes.",
        ["WbioSrvc"] = "Fingerprint and face sign-in.",
        ["WerSvc"] = "Error reports when an app crashes. Without it, crash details are harder to find.",
        ["wisvc"] = "Windows Insider preview builds.",
        ["WMPNetworkSvc"] = "Media sharing from Windows Media Player to other devices.",
        ["WpcMonSvc"] = "Family Safety limits for child accounts.",
        ["WSearch"] = "The search index. Searching files in Start, Explorer and Outlook gets much slower.",
        ["XblAuthManager"] = "Xbox sign-in. Game Pass and many Microsoft Store games need it.",
        ["XblGameSave"] = "Xbox cloud saves. Turning it off can lose synced progress.",
        ["XboxGipSvc"] = "Xbox accessories, including some controllers and headsets.",
        ["XboxNetApiSvc"] = "Xbox online multiplayer.",
    };

    /// <summary>Why well-known Windows services stay locked. Others are locked with a general reason.</summary>
    private static readonly Dictionary<string, string> LockedReasons = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wuauserv"] = "Windows Update needs it.", ["UsoSvc"] = "Windows Update needs it.", ["WaaSMedicSvc"] = "Windows Update needs it.", ["BITS"] = "Windows Update and other downloads need it.",
        ["DoSvc"] = "Windows Update downloads through it. Turn off sharing with the Delivery Optimization tweak instead.", ["TrustedInstaller"] = "Windows Update needs it.", ["CryptSvc"] = "Signature checks and Windows Update need it.",
        ["WinDefend"] = "Security.", ["WdNisSvc"] = "Security.", ["SecurityHealthService"] = "Security.", ["wscsvc"] = "Security.", ["mpssvc"] = "Windows Firewall. The network can stop working without it.", ["BFE"] = "The firewall and network filtering need it.", ["Sense"] = "Security.",
        ["Dhcp"] = "Networking.", ["Dnscache"] = "Networking.", ["nsi"] = "Networking.", ["NlaSvc"] = "Networking.", ["netprofm"] = "Networking.", ["WlanSvc"] = "Wi-Fi.", ["Wcmsvc"] = "Networking.", ["iphlpsvc"] = "IPv6 networking.", ["LanmanWorkstation"] = "Access to shared folders and printers.", ["LanmanServer"] = "File and printer sharing.",
        ["Audiosrv"] = "Sound.", ["AudioEndpointBuilder"] = "Sound.", ["hidserv"] = "Keyboard and headset media keys.",
        ["PlugPlay"] = "Device detection.", ["DeviceInstall"] = "Driver installation.", ["DsmSvc"] = "Driver installation.", ["DeviceAssociationService"] = "Paired devices.", ["bthserv"] = "Bluetooth.", ["Power"] = "Power management.",
        ["GamingServices"] = "Microsoft Store and Game Pass games need it.", ["GamingServicesNet"] = "Microsoft Store and Game Pass games need it.",
        ["VSS"] = "Restore points and backups.", ["swprv"] = "Restore points and backups.", ["SDRSVC"] = "Backups.",
    };

    /// <summary>Third-party services other things on the PC rely on: anti-cheat, security, drivers and audio.</summary>
    private static readonly string[] SensitiveWords =
        ["anti-cheat", "anticheat", "battleye", "vanguard", "antivirus", "anti-virus", "antimalware", "endpoint", "security", "firewall", "nvidia display", "nvdisplay", "amd external events", "realtek audio", "vpn"];

    private static readonly HashSet<string> SensitiveNames = new(StringComparer.OrdinalIgnoreCase)
        { "vgc", "BEService", "EasyAntiCheat", "EasyAntiCheat_EOS", "FACEIT", "NVDisplay.ContainerLocalSystem", "AMD External Events Utility", "RtkAudioUniversalService" };

    public static ServiceAdvice Classify(ServiceInfo s)
    {
        if (ReferenceEquals(s.Advice, ProtectedProcess)) return ProtectedProcess;
        if (LockedReasons.TryGetValue(s.Name, out var why)) return new(ServiceSafety.Locked, why);
        if (s.IsMicrosoft)
        {
            // The name alone isn't enough: only the Windows component of that name is the one described.
            return Optional.TryGetValue(s.Name, out var loses)
                ? new(ServiceSafety.Optional, loses)
                : new(ServiceSafety.Locked, "Part of Windows or a driver. Amethyst only offers services it can say are optional.");
        }
        var text = $"{s.Name} {s.DisplayName} {s.Description}";
        if (SensitiveNames.Contains(s.Name) || SensitiveWords.Any(w => text.Contains(w, StringComparison.OrdinalIgnoreCase)))
            return new(ServiceSafety.Locked, "Security, anti-cheat, VPN and driver services stay as they are. Change them in their own app.");
        return new(ServiceSafety.ThirdParty, "Installed by another program, which may stop working or updating without it.");
    }

    private static readonly HashSet<string> HardwareNames = new(StringComparer.OrdinalIgnoreCase)
        { "bthserv", "BTAGService", "BthAvctpSvc", "Audiosrv", "AudioEndpointBuilder", "Spooler", "PrintNotify", "WlanSvc", "SensorService", "SensrSvc", "SensorDataService", "TabletInputService", "TextInputManagementService",
          "hidserv", "DeviceAssociationService", "DeviceInstall", "DsmSvc", "PlugPlay", "Power", "stisvc", "WbioSrvc", "SCardSvr", "StorSvc", "WiaRpc", "FrameServer", "TapiSrv", "dot3svc" };

    private static readonly string[] HardwareMakers =
        ["nvidia", "nvdisplay", "amd ", "radeon", "intel", "realtek", "logitech", "logi ", "razer", "corsair", "steelseries", "asus", "armoury", "msi ", "gigabyte", "asrock", "bluetooth", "hp ", "canon", "epson", "brother", "synaptics", "elgato", "nzxt"];

    /// <summary>Serves a device: Windows' own device services, and services from hardware makers. For finding them, not for deciding what may change.</summary>
    public static bool IsHardware(ServiceInfo s) =>
        HardwareNames.Contains(s.Name) || (!s.IsMicrosoft && HardwareMakers.Any(m => $"{s.Name} {s.DisplayName} ".Contains(m, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether a service's program is in the Windows folder (not a full publisher check, and only ever used to be stricter).</summary>
    public static bool IsInWindowsFolder(string binaryPath)
    {
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var p = Environment.ExpandEnvironmentVariables(binaryPath).Trim().TrimStart('"');
        if (p.StartsWith(@"\??\", StringComparison.Ordinal)) p = p[4..];
        if (p.StartsWith(@"\SystemRoot", StringComparison.OrdinalIgnoreCase)) p = windows + p[11..];
        // A bare or relative path is resolved by Windows itself, so treat it as part of Windows.
        return p.Length < 2 || p[1] != ':' || p.StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase);
    }
}
