using System.Globalization;
using System.Text.Json.Serialization;

namespace Amethyst.Core.Network;

/// <summary>What kind of link an adapter is. Ethernet-only and Wi-Fi-only settings are kept apart by this.</summary>
public enum ConnectionKind { Ethernet, WiFi, Other }

/// <summary>
/// One advanced property a network driver exposes (Device Manager > adapter > Advanced), as
/// Get-NetAdapterAdvancedProperty reports it. Values are the driver's registry values; display values are its labels.
/// </summary>
public sealed class AdapterProperty
{
    public string Keyword { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? DisplayValue { get; set; }
    public string? Value { get; set; }
    public List<string> ValidValues { get; set; } = [];
    public List<string> ValidDisplayValues { get; set; } = [];
    public string? DefaultValue { get; set; }
    public long? Min { get; set; }
    public long? Max { get; set; }
    public long? Step { get; set; }

    /// <summary>A fixed list of choices.</summary>
    [JsonIgnore] public bool IsEnum => ValidValues.Count > 0;

    /// <summary>A number in a range, such as receive buffers.</summary>
    [JsonIgnore] public bool IsNumeric => !IsEnum && Min != null && Max != null;

    /// <summary>The label the driver shows for a registry value; the value itself when it has none.</summary>
    public string DisplayFor(string? value)
    {
        if (value == null) return "(not set)";
        var i = ValidValues.FindIndex(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i < ValidDisplayValues.Count ? ValidDisplayValues[i] : value;
    }

    /// <summary>True when <paramref name="value"/> is one this driver accepts for the property.</summary>
    public bool Accepts(string value)
    {
        if (IsEnum) return ValidValues.Any(v => string.Equals(v, value, StringComparison.OrdinalIgnoreCase));
        if (IsNumeric)
        {
            if (!long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n)) return false;
            if (n < Min || n > Max) return false;
            return Step is not > 1 || (n - Min!.Value) % Step.Value == 0;
        }
        return false; // free text (MAC address override and the like) is never written by Amethyst
    }
}

/// <summary>A physical network adapter and everything Amethyst reads about it, read-only.</summary>
public sealed class NetAdapterInfo
{
    public string Name { get; set; } = "";
    public string Description { get; set; } = "";
    public string Guid { get; set; } = "";
    public int InterfaceIndex { get; set; }
    public string Status { get; set; } = "";
    public ConnectionKind Kind { get; set; }
    public int NdisMedium { get; set; }
    public string MediaType { get; set; } = "";
    public long LinkSpeedBps { get; set; }
    public bool? FullDuplex { get; set; }
    public string MacAddress { get; set; } = "";
    public string DriverVersion { get; set; } = "";
    public string DriverProvider { get; set; } = "";
    public string DriverDate { get; set; } = "";
    public List<AdapterProperty> Properties { get; set; } = [];

    /// <summary>Device Manager's "Allow the computer to turn off this device to save power": Enabled, Disabled or Unsupported.</summary>
    public string PowerOff { get; set; } = "";
    public bool? Ipv6Enabled { get; set; }
    public List<string> Ipv4Addresses { get; set; } = [];
    public List<string> Ipv6Addresses { get; set; } = [];
    public List<string> Ipv4Gateways { get; set; } = [];
    public List<string> Ipv6Gateways { get; set; } = [];
    public List<string> DnsV4 { get; set; } = [];
    public List<string> DnsV6 { get; set; } = [];
    public bool DnsV4Static { get; set; }
    public bool DnsV6Static { get; set; }
    public int? MtuV4 { get; set; }
    public int? MtuV6 { get; set; }
    public bool? Dhcp { get; set; }
    public string? DhcpServer { get; set; }
    public string? LeaseObtained { get; set; }
    public string? LeaseExpires { get; set; }
    public string? NetworkCategory { get; set; }
    public string? ProfileName { get; set; }
    public string? Ipv4Connectivity { get; set; }
    public string? Ipv6Connectivity { get; set; }
    public long RxPackets { get; set; }
    public long TxPackets { get; set; }
    public long RxErrors { get; set; }
    public long RxDiscards { get; set; }
    public long TxErrors { get; set; }
    public long TxDiscards { get; set; }

    [JsonIgnore] public bool IsUp => string.Equals(Status, "Up", StringComparison.OrdinalIgnoreCase);

    public AdapterProperty? Property(string keyword) =>
        Properties.FirstOrDefault(p => string.Equals(p.Keyword, keyword, StringComparison.OrdinalIgnoreCase));

    [JsonIgnore] public DnsConfig Dns => new(!DnsV4Static, DnsV4Static ? DnsV4 : [], !DnsV6Static, DnsV6Static ? DnsV6 : []);

    /// <summary>The adapter's name, with its kind when the name doesn't already say it.</summary>
    [JsonIgnore] public string Label => Name.Contains(KindLabel, StringComparison.OrdinalIgnoreCase) ? Name : $"{Name} · {KindLabel}";
    [JsonIgnore] public string KindLabel => Kind switch { ConnectionKind.Ethernet => "Ethernet", ConnectionKind.WiFi => "Wi-Fi", _ => "Other" };

    public static string FormatSpeed(long bps) => bps switch
    {
        <= 0 => "not connected",
        >= 1_000_000_000 => (bps / 1_000_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + " Gbps",
        >= 1_000_000 => (bps / 1_000_000.0).ToString("0.#", CultureInfo.InvariantCulture) + " Mbps",
        _ => (bps / 1000.0).ToString("0", CultureInfo.InvariantCulture) + " Kbps",
    };
}

/// <summary>System-wide TCP/IP settings, as Get-NetTCPSetting (Internet template) and Get-NetOffloadGlobalSetting report them.</summary>
public sealed class TcpGlobals
{
    public string? AutoTuning { get; set; }
    public string? Ecn { get; set; }
    public string? CongestionProvider { get; set; }
    public string? Rss { get; set; }
    public string? Rsc { get; set; }
}

/// <summary>Everything Amethyst reads about the network configuration at one moment. Plans and backups work from this.</summary>
public sealed class NetworkSnapshot
{
    public DateTime Captured { get; set; } = DateTime.Now;
    public int Build { get; set; }
    public List<NetAdapterInfo> Adapters { get; set; } = [];
    public TcpGlobals Tcp { get; set; } = new();
    /// <summary>Whether this Windows version's Set-NetAdapterPowerManagement can change "Allow the computer to turn off this device".</summary>
    public bool CanSetPowerOff { get; set; }
    /// <summary>The active power plan's Wireless Adapter Settings > Power Saving Mode index (0 = maximum performance), when the plan has it.</summary>
    public uint? WifiPowerAc { get; set; }
    public uint? WifiPowerDc { get; set; }
    /// <summary>Problems met while reading, shown instead of hiding them.</summary>
    public List<string> Warnings { get; set; } = [];

    /// <summary>The adapter with this GUID; failing that, the only adapter with the same description (its GUID changes when the driver is reinstalled).</summary>
    public NetAdapterInfo? Find(string? guid, string? description = null)
    {
        if (!string.IsNullOrEmpty(guid))
        {
            var byGuid = Adapters.FirstOrDefault(a => string.Equals(a.Guid, guid, StringComparison.OrdinalIgnoreCase));
            if (byGuid != null) return byGuid;
        }
        if (string.IsNullOrEmpty(description)) return null;
        var same = Adapters.Where(a => string.Equals(a.Description, description, StringComparison.OrdinalIgnoreCase)).ToList();
        return same.Count == 1 ? same[0] : null;
    }

    [JsonIgnore] public bool HasWifi => Adapters.Any(a => a.Kind == ConnectionKind.WiFi);
    [JsonIgnore] public bool HasEthernet => Adapters.Any(a => a.Kind == ConnectionKind.Ethernet);
}
