using System.Net;
using System.Net.Sockets;

namespace Amethyst.Core.Network;

/// <summary>
/// The DNS servers set on one adapter: per address family, either automatic (from DHCP / router advertisements) or a
/// fixed list. Stored in backups as a short canonical string such as "v4=1.1.1.1,1.0.0.1;v6=auto".
/// </summary>
public sealed record DnsConfig(bool V4Auto, IReadOnlyList<string> V4, bool V6Auto, IReadOnlyList<string> V6)
{
    public static readonly DnsConfig Automatic = new(true, [], true, []);

    public string Format() => $"v4={Part(V4Auto, V4)};v6={Part(V6Auto, V6)}";

    private static string Part(bool auto, IReadOnlyList<string> list) => auto || list.Count == 0 ? "auto" : string.Join(",", list);

    public string Describe()
    {
        string D(bool auto, IReadOnlyList<string> l) => auto || l.Count == 0 ? "automatic" : string.Join(", ", l);
        return $"IPv4: {D(V4Auto, V4)} · IPv6: {D(V6Auto, V6)}";
    }

    /// <summary>Parses the canonical form. Throws <see cref="FormatException"/> for anything else, including invalid addresses.</summary>
    public static DnsConfig Parse(string text)
    {
        bool? v4Auto = null, v6Auto = null;
        List<string> v4 = [], v6 = [];
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            if (eq <= 0) throw new FormatException($"'{part}' is not a DNS setting.");
            var key = part[..eq].Trim().ToLowerInvariant();
            var value = part[(eq + 1)..].Trim();
            var auto = value.Equals("auto", StringComparison.OrdinalIgnoreCase);
            var list = auto ? [] : value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
            if (!auto && list.Count == 0) throw new FormatException($"No servers given for {key}.");
            switch (key)
            {
                case "v4":
                    foreach (var s in list) RequireAddress(s, AddressFamily.InterNetwork);
                    v4Auto = auto; v4 = list; break;
                case "v6":
                    foreach (var s in list) RequireAddress(s, AddressFamily.InterNetworkV6);
                    v6Auto = auto; v6 = list; break;
                default: throw new FormatException($"Unknown DNS setting '{key}'.");
            }
        }
        if (v4Auto == null || v6Auto == null) throw new FormatException("A DNS setting needs both v4 and v6.");
        return new DnsConfig(v4Auto.Value, v4, v6Auto.Value, v6);
    }

    /// <summary>Checks a server address for one family. Loopback, unspecified and multicast addresses are refused.</summary>
    public static string? Validate(string text, AddressFamily family)
    {
        if (!IPAddress.TryParse(text.Trim(), out var ip) || ip.AddressFamily != family || text.Contains('%'))
            return $"'{text}' is not a valid {(family == AddressFamily.InterNetwork ? "IPv4" : "IPv6")} address.";
        if (ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any) || ip.Equals(IPAddress.Broadcast)) return $"'{text}' can't be a DNS server.";
        if (family == AddressFamily.InterNetwork && ip.GetAddressBytes()[0] >= 224) return $"'{text}' is a multicast or reserved address.";
        if (ip.IsIPv6Multicast) return $"'{text}' is a multicast address.";
        return null;
    }

    private static void RequireAddress(string s, AddressFamily family)
    {
        if (Validate(s, family) is { } error) throw new FormatException(error);
    }

    /// <summary>Normalises user input (one address per line, or separated by commas or spaces) into a validated list.</summary>
    public static List<string> ParseList(string input, AddressFamily family, out List<string> errors)
    {
        errors = [];
        var list = new List<string>();
        foreach (var raw in input.Split([',', ';', ' ', '\n', '\r', '\t'], StringSplitOptions.RemoveEmptyEntries))
        {
            if (Validate(raw, family) is { } e) errors.Add(e);
            else
            {
                var normal = IPAddress.Parse(raw).ToString();
                if (!list.Contains(normal, StringComparer.OrdinalIgnoreCase)) list.Add(normal);
            }
        }
        return list;
    }
}

public sealed record DnsPresetInfo(string Id, string Name, string[] V4, string[] V6, string Note);

public static class DnsPresets
{
    public static readonly DnsPresetInfo[] All =
    [
        new("cloudflare", "Cloudflare", ["1.1.1.1", "1.0.0.1"], ["2606:4700:4700::1111", "2606:4700:4700::1001"],
            "No filtering. Anycast with many locations, so usually among the closest resolvers."),
        new("google", "Google", ["8.8.8.8", "8.8.4.4"], ["2001:4860:4860::8888", "2001:4860:4860::8844"],
            "No filtering. Widely used and very reliable."),
        new("quad9", "Quad9", ["9.9.9.9", "149.112.112.112"], ["2620:fe::fe", "2620:fe::9"],
            "Blocks domains on threat-intelligence lists (malware, phishing). Non-profit, no logging of IP addresses."),
        new("opendns", "OpenDNS", ["208.67.222.222", "208.67.220.220"], ["2620:119:35::35", "2620:119:53::53"],
            "Cisco's resolver. Basic phishing protection; optional filtering with a free account."),
    ];

    public static DnsPresetInfo? Find(string id) => All.FirstOrDefault(p => p.Id == id);

    /// <summary>The preset these servers belong to, if all of them come from one.</summary>
    public static DnsPresetInfo? Match(IEnumerable<string> servers)
    {
        var list = servers.ToList();
        if (list.Count == 0) return null;
        return All.FirstOrDefault(p => list.All(s => p.V4.Contains(s, StringComparer.OrdinalIgnoreCase) || p.V6.Contains(s, StringComparer.OrdinalIgnoreCase)));
    }
}
