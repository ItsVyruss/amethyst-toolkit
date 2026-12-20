using System.Globalization;

namespace Amethyst.Core.Network;

/// <summary>Which adapters a setting belongs to. Ethernet-only and Wi-Fi-only settings never cross over.</summary>
public enum AdapterScope { Any, Ethernet, WiFi }

/// <summary>How sure the benefit is. Shown next to every setting so nothing reads as a guaranteed win.</summary>
public enum Evidence
{
    /// <summary>The effect shows up in a measurement Amethyst or a speed test can take.</summary>
    Measurable,
    /// <summary>Helps on some hardware or networks, does nothing on others.</summary>
    Situational,
    /// <summary>Real, but usually smaller than normal internet variation.</summary>
    Minimal,
    /// <summary>No effect on speed or latency while the PC is awake (sleep, wake and power features).</summary>
    NoPerformanceEffect,
}

public enum NetProfile { Balanced, LowLatency, MaxThroughput, MaxStability, Custom }

/// <summary>
/// What Amethyst knows about one setting: what it changes, what it helps, the downsides, the hardware it needs and
/// how measurable the benefit is, plus what each built-in profile does with it.
///
/// Profile intents are small rules resolved against what the adapter actually offers:
/// <c>null</c> leave alone · <c>default</c> the driver's default · <c>max</c> the highest allowed value ·
/// <c>value:A|B</c> the first of these registry values the driver accepts · <c>display:text|text</c> the first choice whose
/// label contains the text. Rules can be chained with ';' as fallbacks ("value:3;default").
/// </summary>
public sealed record SettingInfo(
    string Id,
    string Title,
    AdapterScope Scope,
    string Group,
    string What,
    string Helps,
    string Downsides,
    string Hardware,
    Evidence Evidence,
    string[] Keywords,
    string[] DisplayNames,
    string? Balanced = null,
    string? LowLatency = null,
    string? MaxThroughput = null,
    string? MaxStability = null,
    string? Warning = null)
{
    public string? Intent(NetProfile profile) => profile switch
    {
        NetProfile.Balanced => Balanced,
        NetProfile.LowLatency => LowLatency,
        NetProfile.MaxThroughput => MaxThroughput,
        NetProfile.MaxStability => MaxStability,
        _ => null,
    };

    public string EvidenceLabel => NetKnowledge.EvidenceLabel(Evidence);
}

public static class NetKnowledge
{
    public const string GroupOffload = "Offloads and CPU", GroupBuffers = "Buffers", GroupPower = "Power management",
        GroupWake = "Wake and sleep", GroupLink = "Link", GroupEnergy = "Energy saving", GroupRoaming = "Roaming and band",
        GroupRadio = "Radio", GroupOther = "Other";

    public static string EvidenceLabel(Evidence e) => e switch
    {
        Evidence.Measurable => "Measurable",
        Evidence.Situational => "Situational",
        Evidence.Minimal => "Rarely measurable",
        _ => "No performance effect",
    };

    public static readonly SettingInfo[] Properties =
    [
        // ---------- Any adapter: offloads and CPU ----------
        new("rss", "Receive Side Scaling (RSS)", AdapterScope.Any, GroupOffload,
            "Spreads the work of processing received packets across several CPU cores instead of one.",
            "Downloads and many simultaneous connections at high speeds; stops one core from becoming the bottleneck at 1 Gbps and above.",
            "Practically none on multi-core PCs.",
            "An adapter with more than one receive queue and a multi-core CPU.",
            Evidence.Measurable, ["*RSS"], ["Receive Side Scaling"],
            Balanced: "value:1", LowLatency: "value:1", MaxThroughput: "value:1", MaxStability: "value:1"),
        new("rssQueues", "RSS queues", AdapterScope.Any, GroupOffload,
            "How many hardware receive queues (and so CPU cores) RSS may use.",
            "Very high packet rates, multi-gigabit links.",
            "Slightly more memory and interrupts. Below about 1 Gbps more queues make no difference.",
            "Adapters with RSS. Desktop adapters typically allow 1 to 8 queues.",
            Evidence.Situational, ["*NumRssQueues"], ["RSS Queues", "Number of RSS"],
            Balanced: "default", MaxThroughput: "max"),
        new("rsc", "Receive Segment Coalescing (RSC)", AdapterScope.Any, GroupOffload,
            "Lets the adapter merge consecutive received TCP segments into one larger segment before Windows processes it.",
            "CPU use during large downloads.",
            "Adds a very small amount of batching. Windows turns it off by itself where it can't work (some VPN and virtual-switch setups).",
            "Adapters with RSC support (most Intel and Realtek 2.5 GbE and newer).",
            Evidence.Minimal, ["*RscIPv4", "*RscIPv6"], ["Recv Segment Coalescing", "Receive Segment Coalescing"],
            Balanced: "default", MaxThroughput: "value:1", MaxStability: "default"),
        new("interruptModeration", "Interrupt moderation", AdapterScope.Any, GroupOffload,
            "Groups several received packets into one interrupt instead of interrupting the CPU for every packet.",
            "Lower CPU and DPC load and higher throughput, especially at high packet rates.",
            "Can delay a packet by tens of microseconds. Turning it off raises CPU and DPC load under heavy traffic and can cause dropped packets, which costs far more than it saves.",
            "All modern wired and most wireless adapters.",
            Evidence.Minimal, ["*InterruptModeration"], ["Interrupt Moderation"],
            Balanced: "default", MaxThroughput: "value:1", MaxStability: "value:1",
            Warning: "Turning interrupt moderation off is not recommended for general use. Online-game latency is measured in milliseconds; this saves microseconds and can raise CPU load and packet drops. No Amethyst profile turns it off."),
        new("interruptRate", "Interrupt moderation rate", AdapterScope.Any, GroupOffload,
            "How aggressively interrupts are grouped (Intel adapters). Adaptive lets the driver decide by traffic.",
            "Fine-tuning CPU load against per-packet delay.",
            "Fixed low rates raise CPU load; fixed high rates add delay. Adaptive is right for almost everyone.",
            "Intel adapters.",
            Evidence.Minimal, ["ITR"], ["Interrupt Moderation Rate"],
            Balanced: "default"),
        new("checksum", "Checksum offload", AdapterScope.Any, GroupOffload,
            "The adapter calculates and checks IP, TCP and UDP checksums instead of the CPU.",
            "Lower CPU use for all traffic.",
            "None on working drivers. Turning it off only helps when diagnosing a faulty driver.",
            "Every current adapter.",
            Evidence.Measurable,
            ["*IPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv4", "*TCPChecksumOffloadIPv6", "*UDPChecksumOffloadIPv4", "*UDPChecksumOffloadIPv6", "*TCPUDPChecksumOffloadIPv4", "*TCPUDPChecksumOffloadIPv6"],
            ["Checksum Offload"],
            Balanced: "value:3;default", LowLatency: "value:3;default", MaxThroughput: "value:3;default", MaxStability: "value:3;default",
            Warning: "Turning checksum offload off moves work to the CPU and does not lower latency."),
        new("lso", "Large Send Offload (LSO)", AdapterScope.Any, GroupOffload,
            "Windows hands the adapter large blocks of outgoing data and the adapter cuts them into packets.",
            "Lower CPU use during uploads.",
            "Sends in bursts. A few older drivers had upload stalls with LSO; turning it off fixes those, and otherwise just costs CPU.",
            "Every current wired adapter; some Wi-Fi adapters.",
            Evidence.Situational, ["*LsoV2IPv4", "*LsoV2IPv6", "*LsoV1IPv4"], ["Large Send Offload"],
            Balanced: "default", MaxThroughput: "value:1", MaxStability: "default"),

        // ---------- Any adapter: buffers ----------
        new("receiveBuffers", "Receive buffers", AdapterScope.Any, GroupBuffers,
            "How many packet buffers the adapter keeps ready for incoming data.",
            "Avoids dropped packets during bursts. Worth raising when the Stability page shows received packets discarded.",
            "Uses a little more memory (a few MB at the maximum). Without drops, more buffers change nothing.",
            "Wired adapters; most Wi-Fi drivers don't expose it.",
            Evidence.Situational, ["*ReceiveBuffers"], ["Receive Buffers"],
            Balanced: "default", MaxThroughput: "max", MaxStability: "max"),
        new("transmitBuffers", "Transmit buffers", AdapterScope.Any, GroupBuffers,
            "How many packets can wait in the adapter's send queue.",
            "Sustained uploads at high speed.",
            "A little more memory. Without send-side drops, no effect.",
            "Wired adapters.",
            Evidence.Situational, ["*TransmitBuffers"], ["Transmit Buffers"],
            Balanced: "default", MaxThroughput: "max"),

        // ---------- Any adapter: power ----------
        new("selectiveSuspend", "Selective suspend", AdapterScope.Any, GroupPower,
            "Lets a USB network adapter sleep when it's idle.",
            "Battery life on laptops with USB adapters.",
            "The first packet after an idle period waits for the adapter to wake; some USB adapters drop the link.",
            "USB network adapters only.",
            Evidence.Situational, ["*SelectiveSuspend"], ["Selective Suspend"],
            Balanced: "default", LowLatency: "value:0", MaxStability: "value:0"),
        new("packetCoalescing", "Packet coalescing", AdapterScope.Any, GroupPower,
            "Holds back incoming broadcast and multicast packets briefly so the system can stay idle longer.",
            "Battery life on Modern Standby laptops.",
            "Delays broadcast/multicast traffic such as device discovery. Normal game and web traffic (unicast) isn't held.",
            "Mostly Wi-Fi and laptop adapters.",
            Evidence.Minimal, ["*PacketCoalescing"], ["Packet Coalescing"],
            Balanced: "default"),
        new("arpOffload", "ARP / NS offload", AdapterScope.Any, GroupWake,
            "Lets the adapter answer address lookups while the PC sleeps, so it stays reachable without waking.",
            "Wake-on-LAN and remote access to a sleeping PC.",
            "None while the PC is awake.",
            "Most adapters.",
            Evidence.NoPerformanceEffect, ["*PMARPOffload", "*PMNSOffload", "ARPOffloadEnable", "NSOffloadEnable"], ["ARP Offload", "NS Offload"]),
        new("wake", "Wake on LAN", AdapterScope.Any, GroupWake,
            "Whether network traffic (a magic packet or a pattern) can wake the PC.",
            "Starting the PC remotely.",
            "Pattern wake can wake the PC unexpectedly. None while the PC is awake.",
            "Adapters and motherboards with wake support.",
            Evidence.NoPerformanceEffect,
            ["*WakeOnMagicPacket", "*WakeOnPattern", "*ModernStandbyWoLMagicPacket", "S5WakeOnLan", "WolShutdownLinkSpeed", "*DeviceSleepOnDisconnect"],
            ["Wake on", "Wake-On", "WOL"]),
        new("priorityVlan", "Priority and VLAN tagging", AdapterScope.Any, GroupOther,
            "Whether the adapter adds 802.1p priority and VLAN tags to packets.",
            "Managed networks that use VLANs or QoS tags.",
            "None on a home network.",
            "Most wired adapters.",
            Evidence.NoPerformanceEffect, ["*PriorityVLANTag"], ["Priority & VLAN", "Packet Priority"]),

        // ---------- Ethernet only ----------
        new("speedDuplex", "Speed and duplex", AdapterScope.Ethernet, GroupLink,
            "The link speed and duplex. Auto negotiation lets the adapter and the router or switch agree on the best both support.",
            "Forcing a speed only helps work around a faulty cable or port that negotiates badly; even then, replacing the cable is the real fix.",
            "Forcing a speed turns off negotiation. If the other end still negotiates, you get a duplex mismatch: errors, retransmits and slow transfers. Forcing a speed the cable can't carry leaves no connection at all.",
            "Wired adapters.",
            Evidence.Situational, ["*SpeedDuplex"], ["Speed & Duplex", "Link Speed"],
            Balanced: "value:0", MaxStability: "value:0",
            Warning: "Keep Auto Negotiation unless you're working around a faulty cable or port. Amethyst won't force multi-gigabit speeds; if the link doesn't come back, set this back to Auto Negotiation in Device Manager."),
        new("flowControl", "Flow control", AdapterScope.Ethernet, GroupLink,
            "Lets the adapter and the switch send pause frames to slow each other down instead of dropping packets.",
            "Prevents drops when one side is overwhelmed.",
            "One slow device can pause the link for others, which adds delay under congestion.",
            "Wired adapters and switches that support 802.3x.",
            Evidence.Situational, ["*FlowControl"], ["Flow Control"],
            Balanced: "default", MaxStability: "default"),
        new("jumbo", "Jumbo frames", AdapterScope.Ethernet, GroupLink,
            "Allows packets larger than the standard 1500 bytes on the local network.",
            "Large transfers to a NAS or another PC on the same switch, when every device supports the same jumbo size.",
            "Internet traffic is still 1500 bytes, so it never helps games or downloads. A mismatch with the switch or router causes stalls and broken connections.",
            "Every device on the path (switch, NAS, other PC) set to the same size.",
            Evidence.Situational, ["*JumboPacket", "*JumboFrame"], ["Jumbo Packet", "Jumbo Frame"],
            Warning: "Only use jumbo frames if every device on your local network is set to the same size. It never helps internet traffic."),
        new("eee", "Energy-Efficient Ethernet (EEE)", AdapterScope.Ethernet, GroupEnergy,
            "Puts the link into a low-power idle state between packets (IEEE 802.3az).",
            "Saves a little power.",
            "Waking the link adds a few microseconds. Some adapter and switch combinations drop the link or stutter with EEE on.",
            "Wired adapters and switches that support 802.3az.",
            Evidence.Situational, ["*EEE", "EEELinkAdvertisement", "AdvancedEEE", "EEE"], ["Energy Efficient Ethernet", "Energy-Efficient Ethernet", "Advanced EEE"],
            Balanced: "default", LowLatency: "value:0", MaxStability: "value:0"),
        new("greenEthernet", "Green Ethernet / power saving mode", AdapterScope.Ethernet, GroupEnergy,
            "Vendor power saving (mainly Realtek): lowers signal power for short cables and when the link is idle.",
            "Saves a little power.",
            "Has caused link drops and slow link-up on some boards.",
            "Mainly Realtek adapters.",
            Evidence.Situational, ["EnableGreenEthernet", "GreenEthernet", "PowerSavingMode"], ["Green Ethernet", "Power Saving Mode"],
            Balanced: "default", LowLatency: "value:0", MaxStability: "value:0"),
        new("gigaLite", "Gigabit Lite", AdapterScope.Ethernet, GroupLink,
            "Allows a reduced-speed link (about 500 Mbps) over cables that only have two working pairs (Realtek).",
            "Keeps a link on damaged or 2-pair cables.",
            "If the cable is fine it does nothing; if it's in use, a better cable gives full speed.",
            "Realtek adapters.",
            Evidence.Situational, ["GigaLite"], ["Gigabit Lite"]),
        new("ulp", "Ultra Low Power mode", AdapterScope.Ethernet, GroupEnergy,
            "Intel's deepest power-saving state when the cable is unplugged or the PC sleeps.",
            "Battery life on laptops.",
            "Has been linked to adapters not being detected after sleep.",
            "Intel adapters.",
            Evidence.Situational, ["ULPMode"], ["Ultra Low Power"],
            Balanced: "default", MaxStability: "value:0"),
        new("sips", "System Idle Power Saver", AdapterScope.Ethernet, GroupEnergy,
            "Intel power saving while the system is idle.",
            "Saves a little power.",
            "Can slow the first packets after an idle period.",
            "Intel adapters.",
            Evidence.Minimal, ["SipsEnabled"], ["System Idle Power Saver"],
            Balanced: "default", LowLatency: "value:0", MaxStability: "value:0"),
        new("vlanId", "VLAN ID", AdapterScope.Ethernet, GroupOther,
            "Tags all traffic with a VLAN number.",
            "Managed networks only.",
            "A wrong VLAN ID cuts the connection completely.",
            "Wired adapters.",
            Evidence.NoPerformanceEffect, ["RegVlanid", "VlanID"], ["VLAN ID"],
            Warning: "A wrong VLAN ID disconnects the PC. Leave it at 0 on a home network."),

        // ---------- Wi-Fi only ----------
        new("roaming", "Roaming aggressiveness", AdapterScope.WiFi, GroupRoaming,
            "How readily the adapter scans for and moves to a stronger access point.",
            "Lower: fewer background scans, which cause periodic latency spikes, on a network with one access point. Higher: faster hand-over on mesh or multi-AP networks.",
            "Too low on a mesh network keeps you on a weak access point; too high causes needless roaming.",
            "Mostly Intel adapters (others call it roaming sensitivity).",
            Evidence.Situational, ["RoamAggressiveness", "RoamingAggressiveness", "RoamTrigger"], ["Roaming Aggressiveness", "Roaming Sensitivity"],
            Balanced: "default", LowLatency: "display:medium-low|2."),
        new("preferredBand", "Preferred band", AdapterScope.WiFi, GroupRoaming,
            "Which band the adapter favours when a network offers several.",
            "5 GHz and 6 GHz are faster and less crowded; 2.4 GHz reaches further through walls.",
            "Forcing a preference can keep you on a weaker signal.",
            "Dual- or tri-band adapters and routers.",
            Evidence.Situational, ["RoamingPreferredBandType", "PreferredBand", "BandPreference"], ["Preferred Band", "Band Preference"],
            Balanced: "default"),
        new("mimoPowerSave", "MIMO power save (SMPS)", AdapterScope.WiFi, GroupRadio,
            "Lets the adapter switch off receive antennas when traffic is light.",
            "Battery life.",
            "Throughput drops while antennas are off; ramping back up takes a moment.",
            "802.11n and newer adapters with several antennas.",
            Evidence.Situational, ["MIMOPowerSaveMode", "SMPS"], ["MIMO Power Save"],
            Balanced: "default", LowLatency: "display:no smps", MaxThroughput: "display:no smps", MaxStability: "display:no smps"),
        new("channelWidth", "Channel width", AdapterScope.WiFi, GroupRadio,
            "The widest channel the adapter will use on a band (20, 40, 80 or 160 MHz).",
            "Wider channels carry more data when the air is clear.",
            "On crowded 2.4 GHz, 40 MHz overlaps neighbours and makes things worse. The router decides the width actually used.",
            "Adapters that support wide channels.",
            Evidence.Situational, ["ChannelWidth24", "ChannelWidth52", "ChannelWidth6", "BandwidthCap"], ["Channel Width"],
            Balanced: "default"),
        new("wirelessMode", "Wireless mode", AdapterScope.WiFi, GroupRadio,
            "Which Wi-Fi standards (802.11a/b/g/n/ac/ax/be) the adapter may use.",
            "Only for working around an old router that misbehaves with newer modes.",
            "Restricting modes caps your speed at the older standard.",
            "All Wi-Fi adapters.",
            Evidence.Situational, ["WirelessMode", "IEEE11nMode", "802.11nMode", "VHTMode", "HEMode"], ["Wireless Mode", "802.11n/ac", "802.11ax", "802.11be", "802.11n Mode"],
            Balanced: "default",
            Warning: "Restricting wireless modes caps speed at the older standard."),
        new("throughputBooster", "Throughput booster", AdapterScope.WiFi, GroupRadio,
            "Sends packets in bursts to hold the channel longer (Intel).",
            "Your own upload throughput when others are using the same network.",
            "Takes airtime from every other device on the network, which raises their latency.",
            "Intel adapters.",
            Evidence.Situational, ["ThroughputBoosterEnabled"], ["Throughput Booster"],
            Balanced: "default"),
        new("transmitPower", "Transmit power", AdapterScope.WiFi, GroupRadio,
            "The adapter's radio output power.",
            "Highest gives the best range; lower values only make sense very close to the router.",
            "Lower power shortens range and can cause drops.",
            "Most Wi-Fi adapters.",
            Evidence.Situational, ["IbssTxPower", "TxPower", "TransmitPower"], ["Transmit Power"],
            Balanced: "default", MaxStability: "default"),
        new("uapsd", "U-APSD", AdapterScope.WiFi, GroupPower,
            "A Wi-Fi power-save delivery method used mainly for voice traffic.",
            "Battery life during calls.",
            "Some routers handle it badly, causing call or game stutter.",
            "Intel and other adapters; the router must support WMM power save.",
            Evidence.Minimal, ["uAPSDSupport"], ["U-APSD"],
            Balanced: "default"),
        new("wifiWake", "Wake on wireless", AdapterScope.WiFi, GroupWake,
            "Offloads and wake triggers used while the PC sleeps on Wi-Fi.",
            "Staying reachable during sleep.",
            "None while the PC is awake.",
            "Wi-Fi adapters with Wake on WLAN.",
            Evidence.NoPerformanceEffect, ["ArpOffloadForWowlan", "GTKRekeyingForWoWlan", "NSOffloadForWowlan", "*DeviceSleepOnDisconnect"],
            ["WoWLAN", "Sleep on WoWLAN", "Wake on Magic Packet", "Wake on Pattern"]),
    ];

    /// <summary>Settings that are not adapter properties: TCP/IP, power plan and device power settings.</summary>
    public static readonly SettingInfo AutoTuning = new("autotuning", "Receive window auto-tuning", AdapterScope.Any, "TCP",
        "Lets Windows grow the TCP receive window to match the connection's speed and distance.",
        "Download speed, especially on fast or long-distance connections. Normal is Windows' default.",
        "Restricted or Disabled caps the window and can cut download speed by a lot on fast connections. Experimental is not meant for general use.",
        "None; part of Windows.",
        Evidence.Measurable, [], [],
        Balanced: "Normal", LowLatency: "Normal", MaxThroughput: "Normal", MaxStability: "Normal",
        Warning: "Disabling auto-tuning limits download speed. It is a common old 'tweak' with no latency benefit.");

    public static readonly SettingInfo Ecn = new("ecn", "ECN (Explicit Congestion Notification)", AdapterScope.Any, "TCP",
        "Lets routers mark packets to signal congestion instead of dropping them.",
        "Lower latency under load, but only where the network uses ECN-aware queue management (some ISPs, L4S, modern routers with fq_codel/cake).",
        "Rare broken middleboxes drop ECN-marked connections. Most paths ignore ECN, so the usual effect is none.",
        "Network equipment that marks ECN.",
        Evidence.Situational, [], []);

    public static readonly SettingInfo Congestion = new("congestion", "Congestion control", AdapterScope.Any, "TCP",
        "The algorithm TCP uses to decide how fast to send. CUBIC is Windows' default.",
        "Upload behaviour on lossy or long-distance links. Has no effect on received data, which the sender controls.",
        "Non-default algorithms are less tested on Windows; BBR2 has had compatibility problems with some apps.",
        "None; part of Windows. BBR2 needs Windows 11.",
        Evidence.Situational, [], [],
        Balanced: "CUBIC");

    public static readonly SettingInfo GlobalRss = new("globalRss", "Receive Side Scaling (system)", AdapterScope.Any, "TCP",
        "The system-wide switch for RSS. When off, no adapter can spread receive work across cores.",
        "Throughput at high speeds.",
        "None on multi-core PCs.",
        "Adapters with RSS.",
        Evidence.Measurable, [], [],
        Balanced: "Enabled", LowLatency: "Enabled", MaxThroughput: "Enabled", MaxStability: "Enabled");

    public static readonly SettingInfo GlobalRsc = new("globalRsc", "Receive Segment Coalescing (system)", AdapterScope.Any, "TCP",
        "The system-wide switch for RSC.",
        "CPU use during downloads.",
        "A very small amount of batching.",
        "Adapters with RSC.",
        Evidence.Minimal, [], [],
        Balanced: "Enabled", MaxThroughput: "Enabled", MaxStability: "Enabled");

    public static readonly SettingInfo WifiPower = new("wifiPower", "Wireless adapter power saving", AdapterScope.WiFi, GroupPower,
        "The power plan's Wireless Adapter Settings > Power Saving Mode. Maximum Performance keeps the radio fully awake.",
        "Steadier latency on Wi-Fi: power saving lets the adapter doze between beacons, which shows up as latency spikes.",
        "Uses more battery when set to Maximum Performance on battery.",
        "Wi-Fi adapters; the setting lives in the active power plan.",
        Evidence.Measurable, [], [],
        LowLatency: "0", MaxThroughput: "0", MaxStability: "0");

    public static readonly SettingInfo PowerOff = new("powerOff", "Allow Windows to turn off this device", AdapterScope.Any, GroupPower,
        "Device Manager's power-management checkbox. When allowed, Windows may power the adapter down to save energy.",
        "Turning it off prevents adapters that fail to come back after power-down or sleep.",
        "Slightly higher power use; on laptops, a little less battery life.",
        "All adapters.",
        Evidence.Situational, [], [],
        LowLatency: "Disabled", MaxStability: "Disabled");

    public static readonly SettingInfo NetworkCategory = new("category", "Network profile", AdapterScope.Any, "TCP",
        "Whether Windows treats the network as Private (home, discoverable) or Public (locked down).",
        "Private enables file sharing and device discovery; Public is safer on networks you don't control.",
        "Private on an untrusted network exposes shared folders and discovery to others on it.",
        "None.",
        Evidence.NoPerformanceEffect, [], []);

    public static readonly SettingInfo Ipv6 = new("ipv6", "IPv6", AdapterScope.Any, "TCP",
        "Whether IPv6 is bound to this adapter.",
        "IPv6 gives direct connections where your ISP supports it; some games and Xbox services prefer it.",
        "Microsoft does not support turning IPv6 off; parts of Windows expect it. Only turn it off to work around a specific broken IPv6 network, and turn it back on afterwards.",
        "None.",
        Evidence.Situational, [], [],
        Warning: "Microsoft recommends keeping IPv6 enabled. Disable it only to work around a specific problem.");

    public static readonly SettingInfo Dns = new("dns", "DNS servers", AdapterScope.Any, "DNS",
        "Which servers turn names (like example.com) into addresses.",
        "Name lookups only: how fast a site or game server's name resolves and what's filtered.",
        "DNS does not change ping, jitter or download speed once a connection is open. A distant resolver can send you to a farther CDN server.",
        "None.",
        Evidence.Situational, [], []);

    private static readonly Dictionary<string, SettingInfo> ById = Properties.Concat([AutoTuning, Ecn, Congestion, GlobalRss, GlobalRsc, WifiPower, PowerOff, NetworkCategory, Ipv6, Dns])
        .ToDictionary(s => s.Id);

    public static SettingInfo? Get(string id) => ById.GetValueOrDefault(id);

    /// <summary>The known setting a driver property is, matched by its standard keyword first and its label second.</summary>
    public static SettingInfo? ForProperty(AdapterProperty p)
    {
        foreach (var s in Properties)
            if (s.Keywords.Any(k => string.Equals(k, p.Keyword, StringComparison.OrdinalIgnoreCase))) return s;
        foreach (var s in Properties)
            if (s.DisplayNames.Any(d => p.DisplayName.Contains(d, StringComparison.OrdinalIgnoreCase))) return s;
        return null;
    }

    /// <summary>Whether a setting applies to an adapter of this kind: Ethernet-only settings never reach Wi-Fi adapters and vice versa.</summary>
    public static bool Applies(SettingInfo s, ConnectionKind kind) => s.Scope switch
    {
        AdapterScope.Ethernet => kind == ConnectionKind.Ethernet,
        AdapterScope.WiFi => kind == ConnectionKind.WiFi,
        _ => kind is ConnectionKind.Ethernet or ConnectionKind.WiFi,
    };

    /// <summary>
    /// Resolves a profile intent (see <see cref="SettingInfo"/>) to a registry value this driver accepts, or null when the
    /// intent is "leave alone" or nothing the driver offers fits.
    /// </summary>
    public static string? Resolve(string? intent, AdapterProperty p)
    {
        if (string.IsNullOrWhiteSpace(intent)) return null;
        foreach (var rule in intent.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var v = ResolveOne(rule, p);
            if (v != null) return v;
        }
        return null;
    }

    private static string? ResolveOne(string rule, AdapterProperty p)
    {
        if (rule == "default")
            return p.DefaultValue is { Length: > 0 } d && p.Accepts(d) ? d : null;
        if (rule == "max")
        {
            if (p.IsNumeric) return Accepted(p, p.Max!.Value.ToString(CultureInfo.InvariantCulture)) ?? StepDown(p);
            var nums = p.ValidValues.Select(v => long.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : (long?)null).ToList();
            if (p.IsEnum && nums.All(n => n != null)) return p.ValidValues[nums.IndexOf(nums.Max())];
            return null;
        }
        if (rule.StartsWith("value:", StringComparison.Ordinal))
        {
            foreach (var v in rule[6..].Split('|'))
                if (Accepted(p, v) is { } ok) return ok;
            return null;
        }
        if (rule.StartsWith("display:", StringComparison.Ordinal))
        {
            foreach (var text in rule[8..].Split('|'))
                for (var i = 0; i < p.ValidDisplayValues.Count && i < p.ValidValues.Count; i++)
                    if (p.ValidDisplayValues[i].Contains(text, StringComparison.OrdinalIgnoreCase)) return p.ValidValues[i];
            return null;
        }
        return null;
    }

    private static string? Accepted(AdapterProperty p, string v) =>
        p.Accepts(v) ? (p.IsEnum ? p.ValidValues.First(x => string.Equals(x, v, StringComparison.OrdinalIgnoreCase)) : v) : null;

    /// <summary>The highest value that also fits the driver's step.</summary>
    private static string? StepDown(AdapterProperty p)
    {
        if (p.Step is not > 1) return null;
        var n = p.Min!.Value + (p.Max!.Value - p.Min.Value) / p.Step.Value * p.Step.Value;
        return n.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// True for a speed/duplex choice that forces a link faster than 1 Gbps. Amethyst never writes those: a forced
    /// multi-gigabit link that the other end or the cable can't match leaves no connection.
    /// </summary>
    public static bool IsForcedMultiGig(AdapterProperty p, string value)
    {
        if (!string.Equals(p.Keyword, "*SpeedDuplex", StringComparison.OrdinalIgnoreCase)) return false;
        if (value == "0") return false; // auto negotiation
        var label = p.DisplayFor(value);
        var m = System.Text.RegularExpressions.Regex.Match(label, @"(\d+(?:[.,]\d+)?)\s*Gbps", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        if (m.Success && double.TryParse(m.Groups[1].Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var g)) return g > 1.0;
        // Standard NDIS values above 6 (1 Gbps full duplex) are multi-gig (the 2500/5000/10000 style the drivers use).
        return long.TryParse(value, out var n) && n > 6;
    }

    /// <summary>True when <paramref name="value"/> forces a fixed speed instead of auto negotiation.</summary>
    public static bool IsForcedSpeed(AdapterProperty p, string value) =>
        string.Equals(p.Keyword, "*SpeedDuplex", StringComparison.OrdinalIgnoreCase) && value != "0";
}
