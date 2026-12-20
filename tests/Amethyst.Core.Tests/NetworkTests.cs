using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using Amethyst.Core.Infrastructure;
using Amethyst.Core.Network;

namespace Amethyst.Core.Tests;

/// <summary>Sample snapshots: a Realtek 5GbE wired adapter (values as Windows reports them) and an Intel Wi-Fi adapter.</summary>
internal static class NetFixtures
{
    public const string EthGuid = "{10B47B8B-2928-49EB-B61F-826B5DAAAA1F}";
    public const string WifiGuid = "{5E1A6F3C-1111-4D2B-9C55-0A1B2C3D4E5F}";

    public const string Json = """
        {
          "build": 26100, "canSetPowerOff": false,
          "tcp": { "autoTuning": "Normal", "ecn": "Disabled", "congestion": "CUBIC", "rss": "Enabled", "rsc": "Enabled" },
          "adapters": [
            {
              "name": "Ethernet", "description": "Realtek PCIe 5GbE Family Controller", "guid": "{10B47B8B-2928-49EB-B61F-826B5DAAAA1F}",
              "ifIndex": 3, "status": "Up", "ndis": 14, "media": "802.3", "speed": 1000000000, "fullDuplex": true,
              "mac": "9C-6B-00-00-00-01", "driverVersion": "10.69.1121.2023", "driverProvider": "Realtek", "driverDate": "2023-11-21",
              "props": [
                { "k": "*EEE", "n": "Energy-Efficient Ethernet", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "*FlowControl", "n": "Flow Control", "dv": "Disabled", "v": "0", "vr": ["0","3"], "vd": ["Disabled","Rx & Tx Enabled"], "def": "3" },
                { "k": "*InterruptModeration", "n": "Interrupt Moderation", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "*IPChecksumOffloadIPv4", "n": "IPv4 Checksum Offload", "dv": "Rx & Tx Enabled", "v": "3", "vr": ["0","1","2","3"], "vd": ["Disabled","Tx Enabled","Rx Enabled","Rx & Tx Enabled"], "def": "3" },
                { "k": "*JumboPacket", "n": "Jumbo Frame", "dv": "Disabled", "v": "1514", "vr": ["1514","4088","9014"], "vd": ["Disabled","4088 Bytes","9014 Bytes"], "def": "1514" },
                { "k": "*LsoV2IPv4", "n": "Large Send Offload v2 (IPv4)", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "*NumRssQueues", "n": "Maximum Number of RSS Queues", "dv": "2 Queues", "v": "2", "vr": ["1","2","4"], "vd": ["1 Queue","2 Queues","4 Queues"], "def": "4" },
                { "k": "*ReceiveBuffers", "n": "Receive Buffers", "dv": "256", "v": "256", "vr": [], "vd": [], "def": "512", "min": "32", "max": "4096", "step": "8" },
                { "k": "*TransmitBuffers", "n": "Transmit Buffers", "dv": "256", "v": "256", "vr": [], "vd": [], "def": "512", "min": 64, "max": 4096, "step": 8 },
                { "k": "*RSS", "n": "Receive Side Scaling", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "*SpeedDuplex", "n": "Speed & Duplex", "dv": "1.0 Gbps Full Duplex", "v": "6", "vr": ["0","1","2","3","4","6","2500","5000"],
                  "vd": ["Auto Negotiation","10 Mbps Half Duplex","10 Mbps Full Duplex","100 Mbps Half Duplex","100 Mbps Full Duplex","1.0 Gbps Full Duplex","2.5 Gbps Full Duplex","5.0 Gbps Full Duplex"], "def": "0" },
                { "k": "EnableGreenEthernet", "n": "Green Ethernet", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "PowerSavingMode", "n": "Power Saving Mode", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "*WakeOnMagicPacket", "n": "Wake on Magic Packet", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" },
                { "k": "NetworkAddress", "n": "Network Address", "dv": null, "v": "", "vr": [], "vd": [], "def": "" },
                { "k": "VendorThing", "n": "Vendor Thing", "dv": "On", "v": "1", "vr": ["0","1"], "vd": ["Off","On"], "def": "1" }
              ],
              "powerOff": "Unsupported", "ipv6": true,
              "ipv4": ["192.168.1.162/24"], "ipv6Addr": ["fe80::1/64", "2001:db8::5/64"], "gw4": ["192.168.1.1"], "gw6": [],
              "dns4": ["192.168.1.1"], "dns6": [], "dns4Static": "", "dns6Static": "",
              "mtu4": 1500, "mtu6": 1500, "dhcp": true, "dhcpServer": "192.168.1.1",
              "leaseObtained": "2026-12-20T02:14:05.0000000-05:00", "leaseExpires": "2099-12-21T02:14:05.0000000-05:00",
              "category": "Public", "profile": "Network", "ip4Conn": "Internet", "ip6Conn": "NoTraffic",
              "rxPackets": 1000000, "txPackets": 900000, "rxErrors": 0, "rxDiscards": 12, "txErrors": 0, "txDiscards": 0
            },
            {
              "name": "Wi-Fi", "description": "Intel(R) Wi-Fi 6E AX211 160MHz", "guid": "{5E1A6F3C-1111-4D2B-9C55-0A1B2C3D4E5F}",
              "ifIndex": 12, "status": "Disconnected", "ndis": 9, "media": "Native 802.11", "speed": 0,
              "props": [
                { "k": "RoamAggressiveness", "n": "Roaming Aggressiveness", "dv": "3. Medium", "v": "2", "vr": ["0","1","2","3","4"], "vd": ["1. Lowest","2. Medium-low","3. Medium","4. Medium-High","5. Highest"], "def": "2" },
                { "k": "MIMOPowerSaveMode", "n": "MIMO Power Save Mode", "dv": "Auto SMPS", "v": "0", "vr": ["0","3"], "vd": ["Auto SMPS","No SMPS"], "def": "0" },
                { "k": "RoamingPreferredBandType", "n": "Preferred Band", "dv": "No Preference", "v": "0", "vr": ["0","1","2"], "vd": ["No Preference","Prefer 2.4GHz band","Prefer 5GHz band"], "def": "0" },
                { "k": "*SpeedDuplex", "n": "Speed & Duplex", "dv": "Auto", "v": "0", "vr": ["0","6"], "vd": ["Auto Negotiation","1.0 Gbps Full Duplex"], "def": "0" },
                { "k": "*PacketCoalescing", "n": "Packet Coalescing", "dv": "Enabled", "v": "1", "vr": ["0","1"], "vd": ["Disabled","Enabled"], "def": "1" }
              ],
              "powerOff": "Enabled", "ipv6": true, "ipv4": [], "ipv6Addr": [], "gw4": [], "gw6": [],
              "dns4": [], "dns6": [], "dns4Static": "", "dns6Static": "", "mtu4": 1500, "mtu6": 1500, "dhcp": true,
              "category": null
            }
          ],
          "warnings": []
        }
        """;

    public static NetworkSnapshot Snapshot()
    {
        var s = NetSnapshotParser.Parse(Json);
        s.WifiPowerAc = 1;
        s.WifiPowerDc = 2;
        return s;
    }

    public static NetworkSnapshot Clone(NetworkSnapshot s) =>
        JsonSerializer.Deserialize<NetworkSnapshot>(JsonSerializer.Serialize(s, Infrastructure.Json.Options), Infrastructure.Json.Options)!;
}

/// <summary>An in-memory system: writes change the snapshot it returns, so apply, verify and rollback run for real.</summary>
internal sealed class FakeNetworkSystem(NetworkSnapshot state) : INetworkSystem
{
    public NetworkSnapshot State { get; set; } = state;
    public int AdapterWrites { get; private set; }
    public int Reads { get; private set; }
    public bool FailReads { get; set; }
    /// <summary>Keys whose writes "succeed" but are silently not kept.</summary>
    public HashSet<string> Ignore { get; } = [];
    /// <summary>Keys whose writes throw.</summary>
    public HashSet<string> Throw { get; } = [];
    /// <summary>Adapter values are written, then the adapter restart fails.</summary>
    public bool RestartFails { get; set; }

    public Task<NetworkSnapshot> ReadAsync(CancellationToken ct)
    {
        Reads++;
        if (FailReads) throw new InvalidOperationException("Get-NetAdapter failed");
        return Task.FromResult(NetFixtures.Clone(State));
    }

    private NetAdapterInfo A(NetAdapterInfo a) => State.Find(a.Guid) ?? throw new InvalidOperationException("The adapter is no longer present.");

    public Task<Dictionary<string, string?>> SetAdapterPropertiesAsync(NetAdapterInfo adapter, IReadOnlyList<(string Keyword, string Value)> values, CancellationToken ct)
    {
        AdapterWrites++;
        var errors = new Dictionary<string, string?>();
        foreach (var (k, v) in values)
        {
            if (Throw.Contains(k)) { errors[k] = "The driver rejected the value."; continue; }
            if (!Ignore.Contains(k)) A(adapter).Property(k)!.Value = v;
            errors[k] = null;
        }
        if (RestartFails) throw new InvalidOperationException("Restart-NetAdapter: the device is not ready.");
        return Task.FromResult(errors);
    }

    private Task Do(string key, Action a)
    {
        if (Throw.Contains(key)) throw new InvalidOperationException("netsh: The parameter is incorrect.");
        if (!Ignore.Contains(key)) a();
        return Task.CompletedTask;
    }

    public Task SetTcpGlobalAsync(string key, string value, CancellationToken ct) => Do(key, () =>
    {
        switch (key)
        {
            case "autotuning": State.Tcp.AutoTuning = value; break;
            case "ecn": State.Tcp.Ecn = value; break;
            case "congestion": State.Tcp.CongestionProvider = value; break;
        }
    });

    public Task SetOffloadGlobalAsync(string key, string value, CancellationToken ct) => Do(key, () =>
    {
        if (key == "rss") State.Tcp.Rss = value; else State.Tcp.Rsc = value;
    });

    public Task SetDnsAsync(NetAdapterInfo adapter, DnsConfig config, CancellationToken ct) => Do("dns", () =>
    {
        var a = A(adapter);
        a.DnsV4Static = !config.V4Auto; a.DnsV4 = config.V4Auto ? ["192.168.1.1"] : config.V4.ToList();
        a.DnsV6Static = !config.V6Auto; a.DnsV6 = config.V6Auto ? [] : config.V6.ToList();
    });

    public Task SetConnectionCategoryAsync(NetAdapterInfo adapter, string category, CancellationToken ct) => Do("category", () => A(adapter).NetworkCategory = category);
    public Task SetIpv6BindingAsync(NetAdapterInfo adapter, bool enabled, CancellationToken ct) => Do("ipv6", () => A(adapter).Ipv6Enabled = enabled);
    public Task SetWifiPowerSavingAsync(bool ac, uint value, CancellationToken ct) => Do(ac ? "ac" : "dc", () => { if (ac) State.WifiPowerAc = value; else State.WifiPowerDc = value; });
    public Task SetPowerOffAsync(NetAdapterInfo adapter, bool allowed, CancellationToken ct) => Do("powerOff", () => A(adapter).PowerOff = allowed ? "Enabled" : "Disabled");
}

public class NetworkParsingTests
{
    [Fact]
    public void Parses_ethernet_and_wifi_adapters()
    {
        var s = NetFixtures.Snapshot();
        Assert.Equal(26100, s.Build);
        Assert.Equal("Normal", s.Tcp.AutoTuning);
        Assert.Equal("CUBIC", s.Tcp.CongestionProvider);
        Assert.Equal(2, s.Adapters.Count);

        var eth = s.Find(NetFixtures.EthGuid)!;
        Assert.Equal(ConnectionKind.Ethernet, eth.Kind);
        Assert.True(eth.IsUp);
        Assert.Equal(1_000_000_000, eth.LinkSpeedBps);
        Assert.Equal(["192.168.1.162/24"], eth.Ipv4Addresses);
        Assert.Equal(["192.168.1.1"], eth.Ipv4Gateways);
        Assert.False(eth.DnsV4Static);
        Assert.Equal("v4=auto;v6=auto", eth.Dns.Format());
        Assert.Equal(12, eth.RxDiscards);

        var eee = eth.Property("*eee")!; // keywords are case-insensitive
        Assert.True(eee.IsEnum);
        Assert.Equal("Enabled", eee.DisplayFor("1"));
        var rx = eth.Property("*ReceiveBuffers")!;
        Assert.True(rx.IsNumeric);
        Assert.Equal(32, rx.Min); // numbers arrive as strings from ConvertTo-Json
        Assert.Equal(4096, rx.Max);
        Assert.Equal(8, rx.Step);
        Assert.Equal(64, eth.Property("*TransmitBuffers")!.Min); // or as numbers

        var wifi = s.Find(NetFixtures.WifiGuid)!;
        Assert.Equal(ConnectionKind.WiFi, wifi.Kind);
        Assert.False(wifi.IsUp);
        Assert.Null(wifi.NetworkCategory);
        Assert.True(s.HasWifi && s.HasEthernet);
    }

    [Fact]
    public void Tolerates_windows_powershell_json_quirks()
    {
        const string json = """
            { "build": "22631", "adapters": { "value": [ { "name": "E", "guid": "{00000000-0000-0000-0000-000000000001}", "ndis": "14",
              "ipv4": "10.0.0.2/8", "dns4": { "value": ["1.1.1.1"], "Count": 1 }, "dns4Static": "1.1.1.1",
              "props": { "k": "*RSS", "n": "Receive Side Scaling", "v": "1", "vr": "1", "vd": "Enabled" } } ], "Count": 1 } }
            """;
        var s = NetSnapshotParser.Parse(json);
        var a = Assert.Single(s.Adapters);
        Assert.Equal(22631, s.Build);
        Assert.Equal(ConnectionKind.Ethernet, a.Kind);
        Assert.Equal(["10.0.0.2/8"], a.Ipv4Addresses);
        Assert.Equal(["1.1.1.1"], a.DnsV4);
        Assert.True(a.DnsV4Static);
        Assert.Equal(["1"], Assert.Single(a.Properties).ValidValues);
        Assert.Null(s.Tcp.AutoTuning);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[1,2]")]
    public void Malformed_output_throws_a_readable_error(string json)
    {
        var ex = Assert.Throws<InvalidDataException>(() => NetSnapshotParser.Parse(json));
        Assert.False(string.IsNullOrWhiteSpace(ex.Message));
    }

    [Theory]
    [InlineData(9, "", "Some adapter", ConnectionKind.WiFi)]
    [InlineData(1, "", "Some adapter", ConnectionKind.WiFi)]
    [InlineData(14, "802.3", "Intel(R) Ethernet Controller I225-V", ConnectionKind.Ethernet)]
    [InlineData(0, "", "Intel(R) Wi-Fi 6 AX201 160MHz", ConnectionKind.WiFi)]
    [InlineData(0, "", "Realtek USB GbE Family Controller", ConnectionKind.Ethernet)]
    [InlineData(0, "Native 802.11", "Unknown", ConnectionKind.WiFi)]
    [InlineData(0, "", "Bluetooth Device (Personal Area Network)", ConnectionKind.Other)]
    [InlineData(10, "BlueTooth", "Bluetooth Device", ConnectionKind.Other)]
    [InlineData(8, "", "Mobile Broadband", ConnectionKind.Other)]
    [InlineData(0, "", "Mystery Device", ConnectionKind.Other)]
    public void Classifies_connection_kind(int ndis, string media, string description, ConnectionKind expected) =>
        Assert.Equal(expected, NetSnapshotParser.Classify(ndis, media, description));

    [Fact]
    public void Knowledge_matches_by_keyword_then_label_and_keeps_scopes_apart()
    {
        var s = NetFixtures.Snapshot();
        var eth = s.Find(NetFixtures.EthGuid)!;
        var wifi = s.Find(NetFixtures.WifiGuid)!;
        Assert.Equal("eee", NetKnowledge.ForProperty(eth.Property("*EEE")!)!.Id);
        Assert.Equal("greenEthernet", NetKnowledge.ForProperty(eth.Property("PowerSavingMode")!)!.Id);
        Assert.Null(NetKnowledge.ForProperty(eth.Property("VendorThing")!));
        Assert.Equal("roaming", NetKnowledge.ForProperty(new AdapterProperty { Keyword = "XYZ", DisplayName = "Roaming Sensitivity Level" })!.Id);

        var speed = NetKnowledge.Get("speedDuplex")!;
        Assert.True(NetKnowledge.Applies(speed, ConnectionKind.Ethernet));
        Assert.False(NetKnowledge.Applies(speed, ConnectionKind.WiFi));
        var mimo = NetKnowledge.ForProperty(wifi.Property("MIMOPowerSaveMode")!)!;
        Assert.False(NetKnowledge.Applies(mimo, ConnectionKind.Ethernet));
        Assert.False(NetKnowledge.Applies(NetKnowledge.Get("rss")!, ConnectionKind.Other));

        // Every entry explains itself fully.
        foreach (var info in NetKnowledge.Properties)
        {
            Assert.False(string.IsNullOrWhiteSpace(info.What), info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Helps), info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Downsides), info.Id);
            Assert.False(string.IsNullOrWhiteSpace(info.Hardware), info.Id);
        }
    }

    [Fact]
    public void Intents_resolve_only_to_values_the_driver_offers()
    {
        var eth = NetFixtures.Snapshot().Find(NetFixtures.EthGuid)!;
        Assert.Equal("1", NetKnowledge.Resolve("default", eth.Property("*EEE")!));
        Assert.Equal("4096", NetKnowledge.Resolve("max", eth.Property("*ReceiveBuffers")!));
        Assert.Equal("4", NetKnowledge.Resolve("max", eth.Property("*NumRssQueues")!));
        Assert.Equal("3", NetKnowledge.Resolve("value:3;default", eth.Property("*IPChecksumOffloadIPv4")!));
        Assert.Null(NetKnowledge.Resolve("value:7", eth.Property("*EEE")!));
        Assert.Equal("1", NetKnowledge.Resolve("value:7;default", eth.Property("*EEE")!));
        Assert.Null(NetKnowledge.Resolve(null, eth.Property("*EEE")!));
        Assert.Null(NetKnowledge.Resolve("default", new AdapterProperty { Keyword = "X", ValidValues = ["0", "1"] }));

        var mimo = NetFixtures.Snapshot().Find(NetFixtures.WifiGuid)!.Property("MIMOPowerSaveMode")!;
        Assert.Equal("3", NetKnowledge.Resolve("display:no smps", mimo));

        // A max that doesn't fit the driver's step comes down to the nearest one that does.
        var odd = new AdapterProperty { Keyword = "*ReceiveBuffers", Min = 80, Max = 2050, Step = 8 };
        Assert.Equal("2048", NetKnowledge.Resolve("max", odd));
    }

    [Fact]
    public void Multi_gig_speeds_are_detected_as_forced()
    {
        var p = NetFixtures.Snapshot().Find(NetFixtures.EthGuid)!.Property("*SpeedDuplex")!;
        Assert.False(NetKnowledge.IsForcedMultiGig(p, "0"));
        Assert.False(NetKnowledge.IsForcedMultiGig(p, "6"));
        Assert.True(NetKnowledge.IsForcedMultiGig(p, "2500"));
        Assert.True(NetKnowledge.IsForcedMultiGig(p, "5000"));
        Assert.True(NetKnowledge.IsForcedSpeed(p, "4"));
        Assert.False(NetKnowledge.IsForcedSpeed(p, "0"));
    }
}

public class NetworkValidationTests
{
    private static NetChange Prop(NetworkSnapshot s, string guid, string key, string to) => NetValues.Change(s, new NetTarget(NetSettingKind.AdapterProperty, key, guid), to);

    [Fact]
    public void Unsupported_properties_and_values_are_refused()
    {
        var s = NetFixtures.Snapshot();
        Assert.Null(NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*EEE", "0"), s));
        Assert.Contains("does not support", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*RscIPv4", "1"), s));
        Assert.Contains("not a value", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*EEE", "5"), s));
        Assert.Contains("not a value", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*ReceiveBuffers", "5000"), s));
        Assert.Contains("not a value", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*ReceiveBuffers", "100"), s)); // off the 8-step grid
        Assert.Contains("not a value", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*ReceiveBuffers", "1024; Remove-Item"), s));
        Assert.Null(NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*ReceiveBuffers", "1024"), s));
        Assert.Contains("not a value", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "NetworkAddress", "001122334455"), s)); // free text is never written
        Assert.Contains("multi-gigabit", NetValues.Validate(Prop(s, NetFixtures.EthGuid, "*SpeedDuplex", "2500"), s));
        Assert.Contains("Ethernet-only", NetValues.Validate(Prop(s, NetFixtures.WifiGuid, "*SpeedDuplex", "6"), s));
        Assert.Contains("not present", NetValues.Validate(Prop(s, "{00000000-0000-0000-0000-0000000000AA}", "*EEE", "0"), s));
        Assert.Contains("not valid", NetValues.Validate(new NetChange { Target = new(NetSettingKind.AdapterProperty, "*EEE", "'; rm -rf"), To = "0" }, s));
    }

    [Fact]
    public void System_settings_are_checked_against_fixed_lists_and_this_windows()
    {
        var s = NetFixtures.Snapshot();
        NetChange C(NetSettingKind k, string key, string to, string? guid = null) => new() { Target = new(k, key, guid), To = to };
        Assert.Null(NetValues.Validate(C(NetSettingKind.TcpGlobal, "autotuning", "Restricted"), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.TcpGlobal, "autotuning", "experimental"), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.TcpGlobal, "congestion", "bbr3"), s));
        Assert.Null(NetValues.Validate(C(NetSettingKind.TcpGlobal, "congestion", "BBR2"), s));
        s.Build = 19045;
        Assert.Contains("Windows 11", NetValues.Validate(C(NetSettingKind.TcpGlobal, "congestion", "BBR2"), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.OffloadGlobal, "chimney", "Enabled"), s));
        Assert.Contains("Device Manager", NetValues.Validate(C(NetSettingKind.PowerOff, "powerOff", "Disabled", NetFixtures.WifiGuid), s));
        s.CanSetPowerOff = true;
        Assert.Null(NetValues.Validate(C(NetSettingKind.PowerOff, "powerOff", "Disabled", NetFixtures.WifiGuid), s));
        Assert.Contains("does not support", NetValues.Validate(C(NetSettingKind.PowerOff, "powerOff", "Disabled", NetFixtures.EthGuid), s));
        Assert.Null(NetValues.Validate(C(NetSettingKind.WifiPowerSaving, "ac", "0"), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.WifiPowerSaving, "ac", "4"), s));
        s.WifiPowerAc = null;
        Assert.Contains("no wireless", NetValues.Validate(C(NetSettingKind.WifiPowerSaving, "ac", "0"), s));
        Assert.Contains("not connected", NetValues.Validate(C(NetSettingKind.ConnectionProfile, "category", "Private", NetFixtures.WifiGuid), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.ConnectionProfile, "category", "DomainAuthenticated", NetFixtures.EthGuid), s));
        Assert.NotNull(NetValues.Validate(C(NetSettingKind.Dns, "dns", "v4=999.1.1.1;v6=auto", NetFixtures.EthGuid), s));
        Assert.Null(NetValues.Validate(C(NetSettingKind.Dns, "dns", "v4=1.1.1.1,1.0.0.1;v6=2606:4700:4700::1111", NetFixtures.EthGuid), s));
    }

    [Fact]
    public void Dns_config_round_trips_and_rejects_bad_input()
    {
        var c = new DnsConfig(false, ["1.1.1.1", "1.0.0.1"], true, []);
        Assert.Equal("v4=1.1.1.1,1.0.0.1;v6=auto", c.Format());
        var back = DnsConfig.Parse(c.Format());
        Assert.False(back.V4Auto);
        Assert.Equal(["1.1.1.1", "1.0.0.1"], back.V4);
        Assert.True(back.V6Auto);
        Assert.Equal(DnsConfig.Automatic.Format(), DnsConfig.Parse("v4=auto;v6=auto").Format());

        Assert.Throws<FormatException>(() => DnsConfig.Parse("v4=auto"));
        Assert.Throws<FormatException>(() => DnsConfig.Parse("v4=2606:4700::1111;v6=auto")); // wrong family
        Assert.Throws<FormatException>(() => DnsConfig.Parse("v4=;v6=auto"));
        Assert.Throws<FormatException>(() => DnsConfig.Parse("v5=1.1.1.1;v6=auto"));
        Assert.Throws<FormatException>(() => DnsConfig.Parse("v4=224.0.0.1;v6=auto"));

        var list = DnsConfig.ParseList("1.1.1.1, 1.1.1.1\n8.8.8.8 bogus 0.0.0.0", AddressFamily.InterNetwork, out var errors);
        Assert.Equal(["1.1.1.1", "8.8.8.8"], list);
        Assert.Equal(2, errors.Count);
        Assert.Equal("cloudflare", DnsPresets.Match(["1.1.1.1", "2606:4700:4700::1001"])!.Id);
        Assert.Null(DnsPresets.Match(["1.1.1.1", "8.8.8.8"]));
        Assert.Contains(DnsPresets.All, p => p.Id == "opendns");
        Assert.All(DnsPresets.All, p => { Assert.NotEmpty(p.V4); Assert.NotEmpty(p.V6); });
    }
}

public class NetworkProfileTests
{
    private static Dictionary<string, string> Planned(PlanResult plan, string guid) =>
        plan.Changes.Where(c => c.Target.AdapterGuid == guid && c.Target.Kind == NetSettingKind.AdapterProperty).ToDictionary(c => c.Target.Key, c => c.To);

    [Fact]
    public void Low_latency_turns_off_power_saving_but_keeps_offloads_and_moderation()
    {
        var s = NetFixtures.Snapshot();
        var plan = NetworkProfiles.Plan(NetProfile.LowLatency, s);
        var eth = Planned(plan, NetFixtures.EthGuid);
        Assert.Equal("0", eth["*EEE"]);
        Assert.Equal("0", eth["EnableGreenEthernet"]);
        Assert.Equal("0", eth["PowerSavingMode"]);
        Assert.False(eth.ContainsKey("*InterruptModeration"));
        Assert.False(eth.ContainsKey("*SpeedDuplex"));
        Assert.False(eth.ContainsKey("*WakeOnMagicPacket"));
        Assert.False(eth.ContainsKey("VendorThing"));

        var wifi = Planned(plan, NetFixtures.WifiGuid);
        Assert.Equal("3", wifi["MIMOPowerSaveMode"]);  // "No SMPS"
        Assert.Equal("1", wifi["RoamAggressiveness"]); // "2. Medium-low"
        Assert.False(wifi.ContainsKey("*SpeedDuplex")); // an Ethernet setting never reaches a Wi-Fi adapter
        Assert.Contains(plan.Changes, c => c.Target is { Kind: NetSettingKind.WifiPowerSaving, Key: "ac" } && c.To == "0");
        // "Allow the computer to turn off" can't be set on this Windows: reported, not attempted.
        Assert.DoesNotContain(plan.Changes, c => c.Target.Kind == NetSettingKind.PowerOff);
        Assert.Contains(plan.Skipped, x => x.Contains("Device Manager"));
    }

    [Theory]
    [InlineData(NetProfile.Balanced)]
    [InlineData(NetProfile.LowLatency)]
    [InlineData(NetProfile.MaxThroughput)]
    [InlineData(NetProfile.MaxStability)]
    public void No_profile_disables_offloads_forces_speed_or_touches_dns_and_ipv6(NetProfile profile)
    {
        var s = NetFixtures.Snapshot();
        s.Tcp.AutoTuning = "Disabled";
        var plan = NetworkProfiles.Plan(profile, s);
        foreach (var c in plan.Changes)
        {
            Assert.Null(NetValues.Validate(c, s)); // every planned change is valid on this PC
            Assert.NotEqual(NetSettingKind.Dns, c.Target.Kind);
            Assert.NotEqual(NetSettingKind.Ipv6Binding, c.Target.Kind);
            Assert.NotEqual(NetSettingKind.ConnectionProfile, c.Target.Kind);
            if (c.Target.Kind != NetSettingKind.AdapterProperty) continue;
            var p = s.Find(c.Target.AdapterGuid)!.Property(c.Target.Key)!;
            var id = NetKnowledge.ForProperty(p)?.Id;
            if (id is "interruptModeration" or "checksum" or "lso" or "rss" or "rsc") Assert.NotEqual("0", c.To);
            if (id == "speedDuplex") Assert.Equal("0", c.To);
            Assert.NotEqual("jumbo", id);
        }
        // Auto-tuning goes back to Normal in every profile.
        Assert.Contains(plan.Changes, c => c.Target.Key == "autotuning" && c.To == "Normal");
    }

    [Fact]
    public void Balanced_restores_defaults_and_auto_negotiation()
    {
        var s = NetFixtures.Snapshot();
        var plan = NetworkProfiles.Plan(NetProfile.Balanced, s);
        var eth = Planned(plan, NetFixtures.EthGuid);
        Assert.Equal("0", eth["*SpeedDuplex"]);
        Assert.Equal("3", eth["*FlowControl"]);
        Assert.Equal("512", eth["*ReceiveBuffers"]);
        Assert.Equal("4", eth["*NumRssQueues"]);
        Assert.False(eth.ContainsKey("*EEE")); // already at the driver default
        Assert.True(plan.AlreadySet > 0);
    }

    [Fact]
    public void Max_throughput_raises_buffers_within_driver_limits()
    {
        var s = NetFixtures.Snapshot();
        var eth = Planned(NetworkProfiles.Plan(NetProfile.MaxThroughput, s), NetFixtures.EthGuid);
        Assert.Equal("4096", eth["*ReceiveBuffers"]);
        Assert.Equal("4096", eth["*TransmitBuffers"]);
        Assert.Equal("4", eth["*NumRssQueues"]);
        Assert.False(eth.ContainsKey("*EEE"));
    }

    [Fact]
    public void Profile_on_pc_without_wifi_plans_no_wifi_settings()
    {
        var s = NetFixtures.Snapshot();
        s.Adapters.RemoveAll(a => a.Kind == ConnectionKind.WiFi);
        var plan = NetworkProfiles.Plan(NetProfile.LowLatency, s);
        Assert.DoesNotContain(plan.Changes, c => c.Target.Kind == NetSettingKind.WifiPowerSaving);
        Assert.All(plan.Changes.Where(c => c.Target.AdapterGuid != null), c => Assert.Equal(NetFixtures.EthGuid, c.Target.AdapterGuid));
    }

    [Fact]
    public void Profile_with_no_matching_value_reports_it_as_skipped()
    {
        var s = NetFixtures.Snapshot();
        var eee = s.Find(NetFixtures.EthGuid)!.Property("*EEE")!;
        eee.ValidValues = ["1"]; // a driver that can't turn EEE off
        eee.ValidDisplayValues = ["Enabled"];
        var plan = NetworkProfiles.Plan(NetProfile.LowLatency, s);
        Assert.DoesNotContain(plan.Changes, c => c.Target.Key == "*EEE");
        Assert.Contains(plan.Skipped, x => x.Contains("Energy-Efficient Ethernet"));
    }
}

[Collection("registry")]
public class NetworkApplyTests
{
    private static NetChange Prop(NetworkSnapshot s, string guid, string key, string to) => NetValues.Change(s, new NetTarget(NetSettingKind.AdapterProperty, key, guid), to);

    [Fact]
    public async Task Apply_records_originals_first_and_verifies()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        var changes = new List<NetChange>
        {
            Prop(s, NetFixtures.EthGuid, "*EEE", "0"),
            Prop(s, NetFixtures.EthGuid, "EnableGreenEthernet", "0"),
            NetValues.Change(s, new NetTarget(NetSettingKind.TcpGlobal, "autotuning"), "Restricted"),
        };
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "Test", changes);

        Assert.All(run.Entries, e => Assert.Equal(NetEntryStatus.Applied, e.Status));
        var eee = run.Entries.First(e => e.Target.Key == "*EEE");
        Assert.Equal("1", eee.OriginalValue);
        Assert.Equal("Enabled", eee.OriginalDisplay);
        Assert.Equal("0", eee.NewValue);
        Assert.Equal("Ethernet", eee.AdapterName);
        Assert.Equal("Realtek PCIe 5GbE Family Controller", eee.AdapterDescription);
        Assert.True((DateTime.Now - eee.Time).TotalMinutes < 1);
        Assert.Equal("0", sys.State.Find(NetFixtures.EthGuid)!.Property("*EEE")!.Value);
        Assert.Equal("Restricted", sys.State.Tcp.AutoTuning);
        Assert.Equal(1, sys.AdapterWrites); // both properties, one adapter restart
        Assert.NotNull(run.Finished);

        var saved = NetworkBackupStore.Load(run.Id)!;
        Assert.Equal(3, saved.Entries.Count);
        Assert.True(File.Exists(NetworkBackupStore.BaselineFile));
        Assert.Equal("1", NetworkBackupStore.Baseline()!.Find(NetFixtures.EthGuid)!.Property("*EEE")!.Value);
    }

    [Fact]
    public async Task Apply_reports_failures_unsupported_and_already_set_honestly()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        sys.Throw.Add("ecn");
        sys.Ignore.Add("congestion");
        sys.Throw.Add("*FlowControl");
        var changes = new List<NetChange>
        {
            NetValues.Change(s, new NetTarget(NetSettingKind.TcpGlobal, "ecn"), "Enabled"),
            NetValues.Change(s, new NetTarget(NetSettingKind.TcpGlobal, "congestion"), "NewReno"),
            Prop(s, NetFixtures.EthGuid, "*FlowControl", "3"),
            Prop(s, NetFixtures.EthGuid, "*EEE", "0"),
            Prop(s, NetFixtures.EthGuid, "*RSS", "1"),
            new() { Target = new(NetSettingKind.AdapterProperty, "*RscIPv4", NetFixtures.EthGuid), To = "1", Title = "RSC" },
        };
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "Mixed", changes);
        NetEntryStatus Status(string key) => run.Entries.First(e => e.Target.Key == key).Status;

        Assert.Equal(NetEntryStatus.Failed, Status("ecn"));
        Assert.Contains("parameter is incorrect", run.Entries.First(e => e.Target.Key == "ecn").Message);
        Assert.Equal(NetEntryStatus.Failed, Status("congestion"));
        Assert.Contains("did not keep", run.Entries.First(e => e.Target.Key == "congestion").Message);
        Assert.Equal(NetEntryStatus.Failed, Status("*FlowControl"));
        Assert.Equal(NetEntryStatus.Applied, Status("*EEE")); // other changes still went ahead
        Assert.Equal(NetEntryStatus.AlreadySet, Status("*RSS"));
        Assert.Equal(NetEntryStatus.Unsupported, Status("*RscIPv4"));

        var results = NetworkApplier.Results(run).ToList();
        Assert.Equal(2, results.Count(r => r.Success)); // applied + already set
        Assert.Equal("Disabled", sys.State.Tcp.Ecn);
    }

    [Fact]
    public async Task Error_after_the_value_was_written_is_still_recorded_as_applied_and_undoable()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s)) { RestartFails = true };
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "EEE", [Prop(s, NetFixtures.EthGuid, "*EEE", "0")]);
        var e = Assert.Single(run.Entries);
        Assert.Equal(NetEntryStatus.Applied, e.Status);
        Assert.Contains("not ready", e.Message);
        sys.RestartFails = false;
        Assert.Single(NetworkRollback.ForRun(run, await sys.ReadAsync(default)));
    }

    [Fact]
    public async Task Apply_refuses_values_the_worker_cannot_verify_against_the_system()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        var bad = new List<NetChange>
        {
            new() { Target = new(NetSettingKind.AdapterProperty, "*SpeedDuplex", NetFixtures.EthGuid), To = "5000" },
            new() { Target = new(NetSettingKind.AdapterProperty, "*EEE", NetFixtures.EthGuid), To = "1; Restart-Computer" },
        };
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "Bad", bad);
        Assert.All(run.Entries, e => Assert.Equal(NetEntryStatus.Failed, e.Status));
        Assert.Equal(0, sys.AdapterWrites);
        Assert.Equal("6", sys.State.Find(NetFixtures.EthGuid)!.Property("*SpeedDuplex")!.Value);
    }

    [Fact]
    public async Task Read_failure_stops_before_anything_is_recorded_or_changed()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s)) { FailReads = true };
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "X", [Prop(s, NetFixtures.EthGuid, "*EEE", "0")]));
        Assert.Empty(NetworkBackupStore.Runs());
        Assert.Equal(0, sys.AdapterWrites);
    }

    [Fact]
    public async Task Run_rollback_restores_in_reverse_and_never_rewrites_history()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        var dns = new NetTarget(NetSettingKind.Dns, "dns", NetFixtures.EthGuid);
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Profile, "Profile", [
            Prop(s, NetFixtures.EthGuid, "*EEE", "0"),
            NetValues.Change(s, dns, "v4=1.1.1.1,1.0.0.1;v6=auto"),
            NetValues.Change(s, new NetTarget(NetSettingKind.WifiPowerSaving, "ac"), "0"),
        ]);
        var file = Path.Combine(NetworkBackupStore.Folder, "runs", run.Id + ".json");
        var before = File.ReadAllText(file);
        Assert.Equal("v4=1.1.1.1,1.0.0.1;v6=auto", sys.State.Find(NetFixtures.EthGuid)!.Dns.Format());

        var current = await sys.ReadAsync(default);
        var plan = NetworkRollback.ForRun(run, current);
        Assert.Equal(["ac", "dns", "*EEE"], plan.Select(c => c.Target.Key));
        var undo = await NetworkApplier.ApplyAsync(sys, NetRunKind.Rollback, "Undo", plan);

        Assert.All(undo.Entries, e => Assert.Equal(NetEntryStatus.Applied, e.Status));
        Assert.Equal("1", sys.State.Find(NetFixtures.EthGuid)!.Property("*EEE")!.Value);
        Assert.Equal("v4=auto;v6=auto", sys.State.Find(NetFixtures.EthGuid)!.Dns.Format());
        Assert.Equal(1u, sys.State.WifiPowerAc);
        Assert.Equal(before, File.ReadAllText(file)); // the original run is untouched
        var runs = NetworkBackupStore.Runs();
        Assert.Equal(2, runs.Count);
        var reverted = NetworkBackupStore.RevertedEntryIds(runs);
        Assert.All(run.Entries, e => Assert.Contains(e.Id, reverted));
        // Undoing again finds nothing left to do.
        var skipped = new List<string>();
        Assert.Empty(NetworkRollback.ForRun(run, await sys.ReadAsync(default), skipped));
        Assert.Equal(3, skipped.Count);
    }

    [Fact]
    public async Task Single_setting_rollback_leaves_the_rest()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "Two", [
            Prop(s, NetFixtures.EthGuid, "*EEE", "0"),
            Prop(s, NetFixtures.EthGuid, "PowerSavingMode", "0"),
        ]);
        var entry = run.Entries.First(e => e.Target.Key == "PowerSavingMode");
        var c = NetworkRollback.ForEntry(run, entry, await sys.ReadAsync(default))!;
        Assert.Equal("1", c.To);
        Assert.Equal(entry.Id, c.RevertsEntryId);
        await NetworkApplier.ApplyAsync(sys, NetRunKind.Rollback, "Undo one", [c]);
        var eth = sys.State.Find(NetFixtures.EthGuid)!;
        Assert.Equal("1", eth.Property("PowerSavingMode")!.Value);
        Assert.Equal("0", eth.Property("*EEE")!.Value);
    }

    [Fact]
    public async Task Full_restore_uses_the_value_before_the_first_change()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "First", [Prop(s, NetFixtures.EthGuid, "*ReceiveBuffers", "1024")]);
        var mid = await sys.ReadAsync(default);
        await Task.Delay(20);
        await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "Second", [
            Prop(mid, NetFixtures.EthGuid, "*ReceiveBuffers", "2048"),
            NetValues.Change(mid, new NetTarget(NetSettingKind.TcpGlobal, "ecn"), "Enabled"),
        ]);
        var plan = NetworkRollback.FullRestore(NetworkBackupStore.Runs(), await sys.ReadAsync(default));
        Assert.Equal("256", plan.Single(c => c.Target.Key == "*ReceiveBuffers").To);
        Assert.Equal("Disabled", plan.Single(c => c.Target.Key == "ecn").To);
        await NetworkApplier.ApplyAsync(sys, NetRunKind.Restore, "Restore", plan);
        Assert.Equal("256", sys.State.Find(NetFixtures.EthGuid)!.Property("*ReceiveBuffers")!.Value);
        Assert.Equal("Disabled", sys.State.Tcp.Ecn);
        Assert.Empty(NetworkRollback.FullRestore(NetworkBackupStore.Runs(), await sys.ReadAsync(default)));
    }

    [Fact]
    public async Task Rollback_finds_the_adapter_after_a_driver_reinstall_changes_its_id()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "EEE", [Prop(s, NetFixtures.EthGuid, "*EEE", "0")]);
        const string newGuid = "{AAAAAAAA-2928-49EB-B61F-826B5DAAAA1F}";
        sys.State.Find(NetFixtures.EthGuid)!.Guid = newGuid;

        var plan = NetworkRollback.ForRun(run, await sys.ReadAsync(default));
        Assert.Equal(newGuid, Assert.Single(plan).Target.AdapterGuid);

        sys.State.Adapters.RemoveAll(a => a.Kind == ConnectionKind.Ethernet);
        var skipped = new List<string>();
        Assert.Empty(NetworkRollback.ForRun(run, await sys.ReadAsync(default), skipped));
        Assert.Contains("not present", Assert.Single(skipped));
    }

    [Fact]
    public void Baseline_is_written_once_and_never_overwritten()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        Assert.True(NetworkBackupStore.EnsureBaseline(s));
        var first = File.ReadAllText(NetworkBackupStore.BaselineFile);
        s.Tcp.AutoTuning = "Disabled";
        Assert.False(NetworkBackupStore.EnsureBaseline(s));
        Assert.Equal(first, File.ReadAllText(NetworkBackupStore.BaselineFile));
        Assert.Equal("Normal", NetworkBackupStore.Baseline()!.Tcp.AutoTuning);
    }

    [Fact]
    public async Task Export_contains_baseline_runs_and_current_configuration()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        var sys = new FakeNetworkSystem(NetFixtures.Clone(s));
        await NetworkApplier.ApplyAsync(sys, NetRunKind.Change, "EEE", [Prop(s, NetFixtures.EthGuid, "*EEE", "0")]);
        var path = Path.Combine(env.DataDir, "export.json");
        NetworkBackupStore.Export(path, await sys.ReadAsync(default));
        var export = Json.Load<NetBackupExport>(path)!;
        Assert.NotNull(export.Baseline);
        Assert.NotNull(export.Current);
        var entry = Assert.Single(Assert.Single(export.Runs).Entries);
        Assert.Equal("1", entry.OriginalValue);
        Assert.Equal("0", export.Current!.Find(NetFixtures.EthGuid)!.Property("*EEE")!.Value);
    }

    [Fact]
    public void Run_ids_cannot_escape_the_backup_folder()
    {
        using var env = new TestEnv();
        Assert.Throws<ArgumentException>(() => NetworkBackupStore.Load("..\\..\\settings"));
        Assert.Throws<ArgumentException>(() => NetworkBackupStore.Load(""));
        Assert.Null(NetworkBackupStore.Load("20260101-000000-abcdef"));
    }

    [Fact]
    public async Task Custom_profile_captures_and_reapplies_after_a_reset()
    {
        using var env = new TestEnv();
        var s = NetFixtures.Snapshot();
        s.Find(NetFixtures.EthGuid)!.Property("*EEE")!.Value = "0";
        s.Tcp.Ecn = "Enabled";
        var custom = NetworkProfiles.Capture(s);
        Assert.DoesNotContain(custom.Values, v => v.Target.Key == "*WakeOnMagicPacket"); // no performance effect: not part of a tuning
        Assert.DoesNotContain(custom.Values, v => v.Target.Kind == NetSettingKind.Dns);
        NetworkProfiles.SaveCustom(custom);

        // A driver update resets the adapter, and its GUID changes.
        var after = NetFixtures.Snapshot();
        after.Find(NetFixtures.EthGuid)!.Guid = "{BBBBBBBB-2928-49EB-B61F-826B5DAAAA1F}";
        var plan = NetworkProfiles.Plan(NetProfile.Custom, after, NetworkProfiles.LoadCustom());
        Assert.Contains(plan.Changes, c => c.Target.Key == "*EEE" && c.To == "0" && c.Target.AdapterGuid == "{BBBBBBBB-2928-49EB-B61F-826B5DAAAA1F}");
        Assert.Contains(plan.Changes, c => c.Target.Key == "ecn" && c.To == "Enabled");

        var sys = new FakeNetworkSystem(after);
        var run = await NetworkApplier.ApplyAsync(sys, NetRunKind.Profile, "Custom", plan.Changes);
        Assert.All(run.Entries, e => Assert.Equal(NetEntryStatus.Applied, e.Status));

        Assert.Contains("No Custom profile", Assert.Single(NetworkProfiles.Plan(NetProfile.Custom, s, null).Skipped));
    }
}

public class NetworkDiagnosticsTests
{
    private static LatencyStats Ok(double avg, double loss = 0, double jitter = 1)
    {
        var sent = 20;
        var received = (int)Math.Round(sent * (1 - loss / 100));
        return new LatencyStats(sent, received, avg - 1, avg, avg + 3, avg, jitter, ProbeMethod.Icmp);
    }

    private static readonly LatencyStats None = LatencyStats.From([null, null, null], ProbeMethod.Icmp);

    private static DiagnosticFacts Healthy() => new()
    {
        AnyAdapterUp = true, HasUsableAddress = true, HasGateway = true, Gateway = "192.168.1.1", ConnectionKind = "Ethernet",
        GatewayStats = Ok(1), ExternalIcmp = Ok(12), External = Ok(12), TcpOk = 3, TcpTried = 3,
        SystemDnsOk = true, SystemDnsMs = 8, ConfiguredDnsOk = true, HttpOk = true,
    };

    [Fact]
    public void Healthy_connection_has_no_problem() => Assert.Equal(ProblemArea.None, DiagnosticClassifier.Classify(Healthy()).Area);

    [Fact]
    public void Adapter_problems()
    {
        Assert.Equal(ProblemArea.Adapter, DiagnosticClassifier.Classify(new DiagnosticFacts()).Area);
        var apipa = DiagnosticClassifier.Classify(new DiagnosticFacts { AnyAdapterUp = true, OnlyAutoconfigAddress = true });
        Assert.Equal(ProblemArea.Adapter, apipa.Area);
        Assert.Contains("DHCP", apipa.Headline);
        Assert.Equal(ProblemArea.Adapter, DiagnosticClassifier.Classify(new DiagnosticFacts { AnyAdapterUp = true, HasUsableAddress = true }).Area);
    }

    [Fact]
    public void Gateway_versus_upstream()
    {
        var upstream = Healthy();
        upstream.ExternalIcmp = None; upstream.External = None; upstream.TcpOk = 0; upstream.HttpOk = false;
        Assert.Equal(ProblemArea.Upstream, DiagnosticClassifier.Classify(upstream).Area);

        var gateway = Healthy();
        gateway.GatewayStats = None; gateway.ExternalIcmp = None; gateway.External = None; gateway.TcpOk = 0; gateway.HttpOk = null;
        Assert.Equal(ProblemArea.Gateway, DiagnosticClassifier.Classify(gateway).Area);
    }

    [Fact]
    public void Blocked_ping_is_not_an_outage()
    {
        var f = Healthy();
        f.ExternalIcmp = None;
        f.GatewayStats = None; // routers that ignore ping too
        f.External = new LatencyStats(15, 15, 10, 12, 15, 12, 1, ProbeMethod.Tcp);
        var v = DiagnosticClassifier.Classify(f);
        Assert.Equal(ProblemArea.None, v.Area);
        Assert.Contains(v.Findings, x => x.Title.Contains("Ping is blocked"));
    }

    [Fact]
    public void Dns_problems()
    {
        var f = Healthy();
        f.SystemDnsOk = false; f.ConfiguredDnsOk = false; f.PublicDnsOk = true; f.HttpOk = null;
        var v = DiagnosticClassifier.Classify(f);
        Assert.Equal(ProblemArea.Dns, v.Area);
        Assert.Contains("public resolvers", v.Explanation);

        f.ConfiguredDnsOk = true;
        Assert.Contains("Flush", DiagnosticClassifier.Classify(f).Explanation);
    }

    [Fact]
    public void Captive_portal_and_proxy()
    {
        var portal = Healthy();
        portal.HttpOk = false; portal.CaptivePortal = true;
        Assert.Equal(ProblemArea.Upstream, DiagnosticClassifier.Classify(portal).Area);

        var proxy = Healthy();
        proxy.ExternalIcmp = None; proxy.External = None; proxy.TcpOk = 0; proxy.HttpOk = true;
        var v = DiagnosticClassifier.Classify(proxy);
        Assert.Equal(ProblemArea.None, v.Area);
        Assert.Contains("proxy", v.Headline);
    }

    [Fact]
    public void Quality_problems_say_where_they_start()
    {
        var local = Healthy();
        local.ConnectionKind = "Wi-Fi";
        local.GatewayStats = Ok(3, loss: 10);
        local.External = Ok(15, loss: 10);
        var v = DiagnosticClassifier.Classify(local);
        Assert.Equal(ProblemArea.Quality, v.Area);
        Assert.Contains(v.Findings, x => x.Title.Contains("local network") && x.Detail.Contains("Wi-Fi"));

        var remote = Healthy();
        remote.External = Ok(15, loss: 10);
        Assert.Contains(DiagnosticClassifier.Classify(remote).Findings, x => x.Title.Contains("beyond the router"));

        var jitter = Healthy();
        jitter.External = Ok(30, jitter: 45);
        Assert.Equal(ProblemArea.Quality, DiagnosticClassifier.Classify(jitter).Area);
    }

    [Fact]
    public void Latency_statistics()
    {
        var st = LatencyStats.From([10, 20, null, 30, 10], ProbeMethod.Icmp);
        Assert.Equal(5, st.Sent);
        Assert.Equal(4, st.Received);
        Assert.Equal(20, st.LossPercent);
        Assert.Equal(10, st.Min);
        Assert.Equal(30, st.Max);
        Assert.Equal(17.5, st.Avg);
        Assert.Equal(15, st.Median);
        Assert.Equal((10 + 10 + 20) / 3.0, st.Jitter!.Value, 6); // |20-10|, |30-20|, |10-30|
        Assert.False(LatencyStats.From([null, null], ProbeMethod.Tcp).AnyReply);
        Assert.Equal(100, LatencyStats.From([null, null], ProbeMethod.Tcp).LossPercent);
        Assert.Contains("no replies", LatencyStats.From([], ProbeMethod.Tcp).Describe());
    }

    [Theory]
    [InlineData(10, 12, "A+")]
    [InlineData(10, 35, "A")]
    [InlineData(10, 65, "B")]
    [InlineData(10, 150, "C")]
    [InlineData(10, 300, "D")]
    [InlineData(10, 700, "F")]
    public void Bufferbloat_grades(double idle, double loaded, string grade) => Assert.Equal(grade, LatencyProbe.Grade(idle, loaded));

    [Fact]
    public void Bufferbloat_grade_unknown_without_measurements() => Assert.Equal("?", LatencyProbe.Grade(null, 20));

    [Fact]
    public void Dns_query_packets()
    {
        var q = DnsProbe.BuildQuery(0x1234, "www.example.com");
        Assert.Equal(0x12, q[0]);
        Assert.Equal(0x34, q[1]);
        Assert.Equal(0x01, q[2]); // recursion desired
        Assert.Equal(3, q[12]);   // "www"
        Assert.Equal((byte)'w', q[13]);
        Assert.Equal(12 + 17 + 4, q.Length);
        Assert.Throws<ArgumentException>(() => DnsProbe.BuildQuery(1, "bad..name"));

        var response = (byte[])q.Clone();
        response[2] = 0x81; response[3] = 0x80; // response, NOERROR
        response[7] = 2;                         // two answers
        Assert.Equal((0, 2), DnsProbe.ParseResponse(response, 0x1234));
        response[3] = 0x83; // NXDOMAIN still counts as an answer
        Assert.Equal(3, DnsProbe.ParseResponse(response, 0x1234)!.Value.ResponseCode);
        Assert.Null(DnsProbe.ParseResponse(response, 0x9999)); // someone else's id
        Assert.Null(DnsProbe.ParseResponse(q, 0x1234));        // a query, not a response
        Assert.Null(DnsProbe.ParseResponse(new byte[5], 0x1234));
        Assert.True(new DnsQueryResult(true, 3, 0, 5, null).Ok);
        Assert.False(new DnsQueryResult(true, 2, 0, 5, null).Ok); // SERVFAIL
    }

    [Theory]
    [InlineData(2412, 1, "2.4 GHz")]
    [InlineData(2437, 6, "2.4 GHz")]
    [InlineData(2484, 14, "2.4 GHz")]
    [InlineData(5180, 36, "5 GHz")]
    [InlineData(5745, 149, "5 GHz")]
    [InlineData(5955, 1, "6 GHz")]
    [InlineData(6115, 33, "6 GHz")]
    public void Wifi_channel_and_band_from_frequency(int mhz, int channel, string band)
    {
        Assert.Equal(channel, WifiMath.Channel(mhz));
        Assert.Equal(band, WifiMath.Band(mhz));
    }

    [Fact]
    public void Wifi_names_and_signal()
    {
        Assert.Equal("802.11ax (Wi-Fi 6/6E)", WifiMath.PhyName(10));
        Assert.Equal("Unknown", WifiMath.PhyName(99));
        Assert.Equal(-100, WifiMath.QualityToDbm(0));
        Assert.Equal(-50, WifiMath.QualityToDbm(100));
        Assert.StartsWith("Excellent", WifiMath.SignalLabel(-50));
        Assert.StartsWith("Weak", WifiMath.SignalLabel(-80));
        Assert.Null(WifiMath.Channel(1000));
    }

    [Fact]
    public void Mtu_is_evaluated_not_changed()
    {
        Assert.Equal(FindingLevel.Ok, PathMtu.Evaluate(1500, 1500).Level);
        var pppoe = PathMtu.Evaluate(1500, 1492);
        Assert.Equal(FindingLevel.Info, pppoe.Level);
        Assert.Contains("PPPoE", pppoe.Text);
        Assert.Equal(FindingLevel.Problem, PathMtu.Evaluate(500, 1500).Level);
        Assert.Equal(FindingLevel.Problem, PathMtu.Evaluate(1200, null, ipv6: true).Level);
        Assert.Equal(FindingLevel.Warning, PathMtu.Evaluate(9000 - 1, 1500).Level);
        Assert.Contains("doesn't answer ping", PathMtu.Evaluate(1500, null).Text);
    }

    [Fact]
    public void Stability_assessment_flags_forced_speed_and_discards()
    {
        var s = NetFixtures.Snapshot();
        var findings = NetworkStability.Assess(s.Find(NetFixtures.EthGuid)!, s);
        Assert.Contains(findings, f => f.Title.Contains("forced"));
        Assert.Contains(findings, f => f.Title.Contains("discarded"));
        Assert.Contains(findings, f => f.Title.Contains("DHCP lease valid"));
        Assert.Contains(findings, f => f.Title.Contains("Energy-Efficient Ethernet"));
        Assert.Equal("Not connected", Assert.Single(NetworkStability.Assess(s.Find(NetFixtures.WifiGuid)!, s)).Title);
    }

    [Fact]
    public void Network_jobs_round_trip_through_the_worker_format()
    {
        var job = new Elevation.NetworkApplyJob
        {
            Title = "T", Kind = NetRunKind.Profile,
            Changes = [new NetChange { Target = new(NetSettingKind.AdapterProperty, "*EEE", NetFixtures.EthGuid), To = "0", Title = "EEE" }],
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes<Elevation.OperationJob>(job, Json.Options);
        var back = Assert.IsType<Elevation.NetworkApplyJob>(JsonSerializer.Deserialize<Elevation.OperationJob>(bytes, Json.Options));
        Assert.Equal(NetRunKind.Profile, back.Kind);
        Assert.Equal(new NetTarget(NetSettingKind.AdapterProperty, "*EEE", NetFixtures.EthGuid), Assert.Single(back.Changes).Target);

        var cmd = JsonSerializer.Deserialize<Elevation.OperationJob>(
            JsonSerializer.SerializeToUtf8Bytes<Elevation.OperationJob>(new Elevation.NetworkCommandJob { Command = NetworkCommands.FlushDns }, Json.Options), Json.Options);
        Assert.Equal(NetworkCommands.FlushDns, Assert.IsType<Elevation.NetworkCommandJob>(cmd).Command);
    }

    [Fact]
    public void Powershell_quoting_doubles_single_quotes()
    {
        Assert.Equal("'Wi-Fi'", WindowsNetworkSystem.Q("Wi-Fi"));
        Assert.Equal("'it''s'", WindowsNetworkSystem.Q("it's"));
    }
}
