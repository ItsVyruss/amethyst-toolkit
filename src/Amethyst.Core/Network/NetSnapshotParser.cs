using System.Globalization;
using System.Text.Json;

namespace Amethyst.Core.Network;

/// <summary>
/// Parses the JSON the snapshot script prints. Tolerant of what Windows PowerShell's ConvertTo-Json produces (single
/// values where arrays were expected, numbers as strings, nulls), and strict about structure: anything that isn't
/// the expected document throws <see cref="InvalidDataException"/> with a readable message.
/// </summary>
public static class NetSnapshotParser
{
    public static NetworkSnapshot Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) throw new InvalidDataException("Windows returned no network information.");
        JsonDocument doc;
        try { doc = JsonDocument.Parse(json); }
        catch (JsonException ex) { throw new InvalidDataException("The network information could not be read: " + ex.Message, ex); }
        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("The network information was not in the expected form.");
            var s = new NetworkSnapshot
            {
                Captured = DateTime.Now,
                Build = Int(root, "build") ?? Environment.OSVersion.Version.Build,
                CanSetPowerOff = Bool(root, "canSetPowerOff") ?? false,
            };
            if (root.TryGetProperty("tcp", out var tcp) && tcp.ValueKind == JsonValueKind.Object)
            {
                s.Tcp = new TcpGlobals
                {
                    AutoTuning = Str(tcp, "autoTuning"),
                    Ecn = Str(tcp, "ecn"),
                    CongestionProvider = Str(tcp, "congestion"),
                    Rss = Str(tcp, "rss"),
                    Rsc = Str(tcp, "rsc"),
                };
            }
            foreach (var a in Items(root, "adapters"))
                if (a.ValueKind == JsonValueKind.Object) s.Adapters.Add(Adapter(a));
            s.Warnings.AddRange(List(root, "warnings"));
            return s;
        }
    }

    private static NetAdapterInfo Adapter(JsonElement e)
    {
        var a = new NetAdapterInfo
        {
            Name = Str(e, "name") ?? "",
            Description = Str(e, "description") ?? "",
            Guid = Str(e, "guid") ?? "",
            InterfaceIndex = Int(e, "ifIndex") ?? 0,
            Status = Str(e, "status") ?? "",
            NdisMedium = Int(e, "ndis") ?? 0,
            MediaType = Str(e, "media") ?? "",
            LinkSpeedBps = Long(e, "speed") ?? 0,
            FullDuplex = Bool(e, "fullDuplex"),
            MacAddress = Str(e, "mac") ?? "",
            DriverVersion = Str(e, "driverVersion") ?? "",
            DriverProvider = Str(e, "driverProvider") ?? "",
            DriverDate = Str(e, "driverDate") ?? "",
            PowerOff = Str(e, "powerOff") ?? "",
            Ipv6Enabled = Bool(e, "ipv6"),
            Ipv4Addresses = List(e, "ipv4"),
            Ipv6Addresses = List(e, "ipv6Addr"),
            Ipv4Gateways = List(e, "gw4").Distinct().ToList(),
            Ipv6Gateways = List(e, "gw6").Distinct().ToList(),
            DnsV4 = List(e, "dns4"),
            DnsV6 = List(e, "dns6"),
            DnsV4Static = !string.IsNullOrWhiteSpace(Str(e, "dns4Static")),
            DnsV6Static = !string.IsNullOrWhiteSpace(Str(e, "dns6Static")),
            MtuV4 = Int(e, "mtu4"),
            MtuV6 = Int(e, "mtu6"),
            Dhcp = Bool(e, "dhcp"),
            DhcpServer = Str(e, "dhcpServer"),
            LeaseObtained = Str(e, "leaseObtained"),
            LeaseExpires = Str(e, "leaseExpires"),
            NetworkCategory = Str(e, "category"),
            ProfileName = Str(e, "profile"),
            Ipv4Connectivity = Str(e, "ip4Conn"),
            Ipv6Connectivity = Str(e, "ip6Conn"),
            RxPackets = Long(e, "rxPackets") ?? 0,
            TxPackets = Long(e, "txPackets") ?? 0,
            RxErrors = Long(e, "rxErrors") ?? 0,
            RxDiscards = Long(e, "rxDiscards") ?? 0,
            TxErrors = Long(e, "txErrors") ?? 0,
            TxDiscards = Long(e, "txDiscards") ?? 0,
        };
        // Static DNS is read from the adapter's own registry key; when it's set, the servers listed by Windows are those.
        a.Kind = Classify(a.NdisMedium, a.MediaType, a.Description);
        foreach (var p in Items(e, "props"))
            if (p.ValueKind == JsonValueKind.Object && Str(p, "k") is { Length: > 0 } k)
                a.Properties.Add(new AdapterProperty
                {
                    Keyword = k,
                    DisplayName = Str(p, "n") ?? k,
                    DisplayValue = Str(p, "dv"),
                    Value = Str(p, "v"),
                    ValidValues = List(p, "vr"),
                    ValidDisplayValues = List(p, "vd"),
                    DefaultValue = Str(p, "def") is { Length: > 0 } d ? d : null,
                    Min = Long(p, "min"),
                    Max = Long(p, "max"),
                    Step = Long(p, "step"),
                });
        return a;
    }

    /// <summary>
    /// Ethernet or Wi-Fi, from NDIS_PHYSICAL_MEDIUM (9 = native 802.11, 1 = wireless LAN, 14 = 802.3). Some USB and
    /// virtual-function drivers report "unspecified", so the media type and description are the fallback.
    /// </summary>
    public static ConnectionKind Classify(int ndisMedium, string mediaType, string description)
    {
        switch (ndisMedium)
        {
            case 9 or 1: return ConnectionKind.WiFi;
            case 14: return ConnectionKind.Ethernet;
            case 8 or 10 or 2 or 3 or 4 or 5 or 6 or 7 or 11 or 12 or 13 or 16 or 17 or 18 or 20: return ConnectionKind.Other;
        }
        if (mediaType.Contains("802.11", StringComparison.OrdinalIgnoreCase)) return ConnectionKind.WiFi;
        var d = description;
        if (d.Contains("Wi-Fi", StringComparison.OrdinalIgnoreCase) || d.Contains("Wireless", StringComparison.OrdinalIgnoreCase)
            || d.Contains("WLAN", StringComparison.OrdinalIgnoreCase) || d.Contains("802.11", StringComparison.OrdinalIgnoreCase))
            return ConnectionKind.WiFi;
        if (d.Contains("Bluetooth", StringComparison.OrdinalIgnoreCase)) return ConnectionKind.Other;
        if (mediaType.Contains("802.3", StringComparison.OrdinalIgnoreCase) || d.Contains("Ethernet", StringComparison.OrdinalIgnoreCase)
            || d.Contains("GbE", StringComparison.OrdinalIgnoreCase) || d.Contains("LAN", StringComparison.OrdinalIgnoreCase))
            return ConnectionKind.Ethernet;
        return ConnectionKind.Other;
    }

    // ---------- tolerant readers ----------

    private static IEnumerable<JsonElement> Items(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) yield break;
        // ConvertTo-Json in Windows PowerShell sometimes wraps arrays as {"value": [...], "Count": n}.
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("value", out var inner)) v = inner;
        if (v.ValueKind == JsonValueKind.Array) { foreach (var x in v.EnumerateArray()) yield return x; }
        else if (v.ValueKind == JsonValueKind.Object) yield return v;
    }

    private static List<string> List(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return [];
        if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("value", out var inner)) v = inner;
        return v.ValueKind switch
        {
            JsonValueKind.Array => v.EnumerateArray().Select(Text).Where(x => !string.IsNullOrEmpty(x)).Select(x => x!).ToList(),
            JsonValueKind.String or JsonValueKind.Number => Text(v) is { Length: > 0 } one ? [one] : [],
            _ => [],
        };
    }

    private static string? Text(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.String => v.GetString(),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.True => "True",
        JsonValueKind.False => "False",
        _ => null,
    };

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) ? Text(v) : null;

    private static long? Long(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out var d)) return (long)d;
        if (v.ValueKind == JsonValueKind.String && long.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    private static int? Int(JsonElement e, string name) => Long(e, name) is { } n && n is >= int.MinValue and <= int.MaxValue ? (int)n : null;

    private static bool? Bool(JsonElement e, string name)
    {
        if (!e.TryGetProperty(name, out var v)) return null;
        return v.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(v.GetString(), out var b) ? b : null,
            _ => null,
        };
    }
}
